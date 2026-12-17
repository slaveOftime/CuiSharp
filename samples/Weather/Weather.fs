// ---------------------------------------------------------------------------
// Weather widget - F# on CuiSharp, published as one self-contained NativeAOT exe.
//
// Weather is Open-Meteo (no API key): geocoding for the city, one forecast call
// for the current conditions, the next 12 hours and 7 days. The last response
// is cached under %LOCALAPPDATA%/CuiWeather so the widget paints immediately and
// still has something to show when the network is down.
//
//   run     dotnet run
//   dev     dotnet run --project Weather.fsproj
//   ship    dotnet publish -c Release -r win-x64 -o artifacts
//           (one self-contained exe; CUI is linked in)
//   icon    Weather.ico - used for the executable and window icons
//   drive   $env:CUISHARP_HEADLESS="1"; dotnet run
//           then type: tree, png shot.png, quit
//
// STRUCTURE (top to bottom)
//   Text            toUiText, the string -> UiText bridge
//   Conditions      WMO weather code -> Sky, label
//   Format          temperature, rain and labels
//   Model           Place, CurrentWeather, HourPoint, DayPoint, Forecast, ViewState
//   WeatherApi      Open-Meteo URLs and the JsonDocument parsers
//   Store           place, raw response cache and window placement on disk
//   WeatherService  background fetch, cancellation, 10 minute refresh
//   AppTheme        the aurora palette this widget draws with
//   Widgets         composed sky indicator, header drag strip, current conditions, hourly strip
//   WidgetState     the mutable unit switch
//   Dashboard       the widget layout, window options
//   Entry           load cache -> service -> CuiApp.Run
//
// CRITICAL
//   - A frame is synchronous; the network runs in WeatherService, never in Draw.
//   - Ui and every scope are ref structs: `use` them, never capture or await them.
//   - F# `use` disposes at the end of the enclosing function, so each region is
//     its own function and siblings are never drawn inside the previous scope.
//   - NativeAOT trims reflection: use Console/ToString, not F# printf helpers,
//     and never print a record with %A.
// ---------------------------------------------------------------------------

open System
open System.Globalization
open System.IO
open System.Net.Http
open System.Text
open System.Text.Json
open System.Threading
open CuiSharp
open CuiSharp.Hosting

// ---------------------------------------------------------------------------
// Text
// ---------------------------------------------------------------------------

/// UiText copies a string into the frame arena. The implicit C# conversion is
/// not applied to every F# expression, so computed text goes through this.
let toUiText (value: string) : UiText = UiText.op_Implicit value

let iconText (size: float32) (color: Color) =
    TextOpts(Font = Font.Icons, Size = size, Color = color)

let truncate (limit: int) (value: string) =
    if value.Length > limit then
        value.Substring(0, limit - 3) + "..."
    else
        value

// ---------------------------------------------------------------------------
// Conditions
// ---------------------------------------------------------------------------

type Sky =
    | Clear
    | Partly
    | Cloudy
    | Fog
    | Rain
    | Snow
    | Storm

module Conditions =
    /// One table answers both questions a weather code asks — how to draw it and
    /// how to name it — so a code cannot be drawn as one sky and captioned as another.
    let describe code =
        match code with
        | 0 -> Clear, "Clear sky"
        | 1 -> Partly, "Mostly clear"
        | 2 -> Partly, "Partly cloudy"
        | 3 -> Cloudy, "Overcast"
        | 45
        | 48 -> Fog, "Fog"
        | 51
        | 53
        | 55 -> Rain, "Drizzle"
        | 56
        | 57 -> Rain, "Freezing drizzle"
        | 61 -> Rain, "Light rain"
        | 63 -> Rain, "Rain"
        | 65 -> Rain, "Heavy rain"
        | 66
        | 67 -> Rain, "Freezing rain"
        | 71 -> Snow, "Light snow"
        | 73 -> Snow, "Snow"
        | 75 -> Snow, "Heavy snow"
        | 77 -> Snow, "Snow grains"
        | 80
        | 81 -> Rain, "Showers"
        | 82 -> Rain, "Heavy showers"
        | 85
        | 86 -> Snow, "Snow showers"
        | 95 -> Storm, "Thunderstorm"
        | 96
        | 99 -> Storm, "Storm with hail"
        | _ -> Cloudy, "Cloudy"

    let ofCode code = fst (describe code)

    let label code = snd (describe code)

// ---------------------------------------------------------------------------
// Formatting
// ---------------------------------------------------------------------------

module Fmt =
    let private invariant = CultureInfo.InvariantCulture

    let toFahrenheit celsius = celsius * 9.0 / 5.0 + 32.0

    let tempValue unitIndex celsius =
        if unitIndex = 0 then celsius else toFahrenheit celsius

    let temp unitIndex celsius =
        (tempValue unitIndex celsius).ToString("0", invariant) + "°"

    let one (value: float) = value.ToString("0.0", invariant)

    let whole (value: float) = value.ToString("0", invariant)

    let percent (value: int) = value.ToString(invariant) + "%"

    let rain millimetres =
        if millimetres <= 0.0 then
            "0 mm"
        else
            one millimetres + " mm"

    let private compassPoints =
        [| "N"
           "NNE"
           "NE"
           "ENE"
           "E"
           "ESE"
           "SE"
           "SSE"
           "S"
           "SSW"
           "SW"
           "WSW"
           "W"
           "WNW"
           "NW"
           "NNW" |]

    let compass degrees =
        let index = int (Math.Round(float degrees / 22.5)) % 16
        compassPoints.[(index + 16) % 16]

    let hourLabel (iso: string) =
        if iso.Length >= 16 then iso.Substring(11, 5) else iso

    let dayLabel (iso: string) =
        try
            DateTime.Parse(iso, invariant).ToString("ddd", invariant)
        with _ ->
            iso

// ---------------------------------------------------------------------------
// Model
// ---------------------------------------------------------------------------

type Place =
    { Name: string
      Country: string
      Latitude: float
      Longitude: float
      Timezone: string }

type CurrentWeather =
    { TempC: float
      FeelsC: float
      Humidity: int
      WindKph: float
      WindDegrees: int
      Code: int
      IsDay: bool
      Pressure: float
      PrecipMm: float }

type HourPoint =
    { Label: string
      TempC: float
      RainChance: int
      Code: int
      IsDay: bool }

type DayPoint =
    { Date: string
      Label: string
      Code: int
      MaxC: float
      MinC: float
      RainChance: int }

type Forecast =
    { Place: Place
      Current: CurrentWeather
      Hours: HourPoint[]
      Days: DayPoint[]
      Sunrise: string
      Sunset: string
      UpdatedUtc: DateTimeOffset }

type ViewState =
    | Loading
    | Ready of Forecast
    | Failed of string

let isReady =
    function
    | Ready _ -> true
    | _ -> false

// ---------------------------------------------------------------------------
// Open-Meteo
// ---------------------------------------------------------------------------

module Json =
    let private prop (name: string) (element: JsonElement) =
        match element.TryGetProperty name with
        | true, value -> Some value
        | _ -> None

    let string name element =
        element
        |> prop name
        |> Option.bind (fun value -> Option.ofObj (value.GetString()))
        |> Option.defaultValue ""

    let number name element =
        match prop name element with
        | Some value when value.ValueKind = JsonValueKind.Number -> value.GetDouble()
        | _ -> 0.0

    let integer name element = int (number name element)

    let flag name element =
        match prop name element with
        | Some value when value.ValueKind = JsonValueKind.True -> true
        // Open-Meteo sends is_day as 0/1 numbers in the current block.
        | Some value when value.ValueKind = JsonValueKind.Number -> value.GetDouble() <> 0.0
        | _ -> false

    let floats (element: JsonElement) =
        if element.ValueKind = JsonValueKind.Array then
            [| for i in 0 .. element.GetArrayLength() - 1 -> element.[i].GetDouble() |]
        else
            [||]

    let optionalFloats name element =
        match prop name element with
        | Some value -> floats value
        | _ -> [||]

    let strings (element: JsonElement) =
        if element.ValueKind = JsonValueKind.Array then
            [| for i in 0 .. element.GetArrayLength() - 1 ->
                   match element.[i].GetString() with
                   | null -> ""
                   | value -> value |]
        else
            [||]

module WeatherApi =
    let geocodeUrl (city: string) =
        "https://geocoding-api.open-meteo.com/v1/search?name="
        + Uri.EscapeDataString city
        + "&count=1&language=en&format=json"

    let forecastUrl (place: Place) =
        let lat = place.Latitude.ToString("0.####", CultureInfo.InvariantCulture)
        let lon = place.Longitude.ToString("0.####", CultureInfo.InvariantCulture)

        "https://api.open-meteo.com/v1/forecast?latitude="
        + lat
        + "&longitude="
        + lon
        + "&current=temperature_2m,relative_humidity_2m,apparent_temperature,is_day,precipitation,weather_code,wind_speed_10m,wind_direction_10m,surface_pressure"
        + "&hourly=temperature_2m,precipitation_probability,weather_code,is_day"
        + "&daily=weather_code,temperature_2m_max,temperature_2m_min,sunrise,sunset,precipitation_probability_max"
        + "&timezone=auto&forecast_days=7&wind_speed_unit=kmh"

    let getText (client: HttpClient) (url: string) =
        async {
            let! token = Async.CancellationToken
            let! text = client.GetStringAsync(url, token) |> Async.AwaitTask
            return text
        }

    let parsePlace (text: string) : Place option =
        use document = JsonDocument.Parse text
        let root = document.RootElement

        match root.TryGetProperty "results" with
        | true, results when results.ValueKind = JsonValueKind.Array && results.GetArrayLength() > 0 ->
            let first = results.[0]

            Some
                { Name = Json.string "name" first
                  Country = Json.string "country" first
                  Latitude = Json.number "latitude" first
                  Longitude = Json.number "longitude" first
                  Timezone = Json.string "timezone" first }
        | _ -> None

    let parseForecast (place: Place) (updated: DateTimeOffset) (text: string) : Forecast =
        use document = JsonDocument.Parse text
        let root = document.RootElement
        let current = root.GetProperty "current"
        let hourly = root.GetProperty "hourly"
        let daily = root.GetProperty "daily"

        let currentWeather =
            { TempC = Json.number "temperature_2m" current
              FeelsC = Json.number "apparent_temperature" current
              Humidity = Json.integer "relative_humidity_2m" current
              WindKph = Json.number "wind_speed_10m" current
              WindDegrees = Json.integer "wind_direction_10m" current
              Code = Json.integer "weather_code" current
              IsDay = Json.flag "is_day" current
              Pressure = Json.number "surface_pressure" current
              PrecipMm = Json.number "precipitation" current }

        let dayTimes = Json.strings (daily.GetProperty "time")
        let dayCodes = Json.floats (daily.GetProperty "weather_code")
        let dayMax = Json.floats (daily.GetProperty "temperature_2m_max")
        let dayMin = Json.floats (daily.GetProperty "temperature_2m_min")
        let dayRain = Json.floats (daily.GetProperty "precipitation_probability_max")
        let sunrises = Json.strings (daily.GetProperty "sunrise")
        let sunsets = Json.strings (daily.GetProperty "sunset")

        let hourTimes = Json.strings (hourly.GetProperty "time")
        let hourTemps = Json.floats (hourly.GetProperty "temperature_2m")
        let hourRain = Json.floats (hourly.GetProperty "precipitation_probability")
        let hourCodes = Json.floats (hourly.GetProperty "weather_code")
        // Older caches predate hourly is_day; fall back to the current daylight flag.
        let hourDay =
            Json.optionalFloats "is_day" hourly
            |> Array.map (fun value -> value <> 0.0)

        let pick (fallback: 'a) (values: 'a[]) index =
            if index < values.Length then values.[index] else fallback

        let nowIso = Json.string "time" current

        let start =
            hourTimes
            |> Array.tryFindIndex (fun time -> String.CompareOrdinal(time, nowIso) >= 0)
            |> Option.defaultValue 0

        let last = min (start + 11) (hourTimes.Length - 1)

        let hours =
            if hourTimes.Length = 0 then
                [||]
            else
                [| for i in start..last ->
                       { Label = Fmt.hourLabel hourTimes.[i]
                         TempC = pick 0.0 hourTemps i
                         RainChance = pick 0.0 hourRain i |> int
                         Code = pick 0.0 hourCodes i |> int
                         IsDay = pick currentWeather.IsDay hourDay i } |]

        let days =
            [| for i in 0 .. dayTimes.Length - 1 ->
                   { Date = dayTimes.[i]
                     Label = Fmt.dayLabel dayTimes.[i]
                     Code = pick 0.0 dayCodes i |> int
                     MaxC = pick 0.0 dayMax i
                     MinC = pick 0.0 dayMin i
                     RainChance = pick 0.0 dayRain i |> int } |]

        let firstOf (values: string[]) =
            values |> Array.tryHead |> Option.defaultValue "" |> Fmt.hourLabel

        { Place = place
          Current = currentWeather
          Hours = hours
          Days = days
          Sunrise = firstOf sunrises
          Sunset = firstOf sunsets
          UpdatedUtc = updated }

// ---------------------------------------------------------------------------
// Disk
// ---------------------------------------------------------------------------

module Store =
    let stateRoot () =
        let fromEnvironment =
            Environment.GetEnvironmentVariable "CUISHARP_STATE_HOME"
            |> Option.ofObj
            |> Option.filter (fun root -> root.Length > 0)

        match fromEnvironment with
        | Some root -> Path.Combine(root, "CuiWeather")
        | None -> Path.Combine(Environment.GetFolderPath Environment.SpecialFolder.LocalApplicationData, "CuiWeather")

    let windowPath = Path.Combine(stateRoot (), "window.txt")
    let placePath = Path.Combine(stateRoot (), "place.txt")
    let cachePath = Path.Combine(stateRoot (), "forecast.json")

    let defaultPlace =
        { Name = "Shanghai"
          Country = "China"
          Latitude = 31.2222
          Longitude = 121.4581
          Timezone = "Asia/Shanghai" }

    let private ensure () =
        let root = stateRoot ()

        if not (Directory.Exists root) then
            Directory.CreateDirectory root |> ignore

    let loadPlace () =
        try
            if File.Exists placePath then
                match File.ReadAllText(placePath).Split('\t') with
                | [| name; country; lat; lon; timezone |] ->
                    Some
                        { Name = name
                          Country = country
                          Latitude = Double.Parse(lat, CultureInfo.InvariantCulture)
                          Longitude = Double.Parse(lon, CultureInfo.InvariantCulture)
                          Timezone = timezone }
                | _ -> None
            else
                None
        with _ ->
            None

    let savePlace (place: Place) =
        try
            ensure ()

            let line =
                String.Join(
                    "\t",
                    [| place.Name
                       place.Country
                       place.Latitude.ToString("R", CultureInfo.InvariantCulture)
                       place.Longitude.ToString("R", CultureInfo.InvariantCulture)
                       place.Timezone |]
                )

            File.WriteAllText(placePath, line, Encoding.UTF8)
        with _ ->
            ()

    let loadForecast () =
        try
            if File.Exists cachePath then
                let written =
                    DateTime.SpecifyKind(File.GetLastWriteTimeUtc cachePath, DateTimeKind.Utc)

                Some(File.ReadAllText(cachePath, Encoding.UTF8), DateTimeOffset written)
            else
                None
        with _ ->
            None

    let saveForecast (text: string) =
        try
            ensure ()
            File.WriteAllText(cachePath, text, Encoding.UTF8)
        with _ ->
            ()

// ---------------------------------------------------------------------------
// WeatherService
// ---------------------------------------------------------------------------

/// The next local whole or half hour after an attempt, so automatic refreshes
/// land on 08:00, 08:30, 09:00 instead of drifting from the last fetch.
let private nextHalfHour (time: DateTimeOffset) =
    let local = time.ToLocalTime()

    if local.Minute < 30 then
        DateTimeOffset(local.Year, local.Month, local.Day, local.Hour, 30, 0, local.Offset)
    else
        let following = local.AddHours 1.0
        DateTimeOffset(following.Year, following.Month, following.Day, following.Hour, 0, 0, following.Offset)

type WeatherService(initialPlace: Place, initialView: ViewState) =
    let gate = obj ()
    let client = new HttpClient(Timeout = TimeSpan.FromSeconds 20.0)
    let mutable view = initialView
    let mutable place = initialPlace
    let mutable busy = false
    let mutable lastAttempt = DateTimeOffset.MinValue
    let mutable generation = 0
    let mutable source: CancellationTokenSource option = None

    let cancelCurrent () =
        source |> Option.iter (fun cts -> cts.Cancel())
        source <- None

    let succeed currentGeneration newPlace forecast =
        lock gate (fun () ->
            if currentGeneration = generation then
                match newPlace with
                | Some found -> place <- found
                | None -> ()

                view <- Ready forecast
                busy <- false
                lastAttempt <- DateTimeOffset.UtcNow)

    let fail currentGeneration replaceReady message =
        lock gate (fun () ->
            if currentGeneration = generation then
                busy <- false
                lastAttempt <- DateTimeOffset.UtcNow

                if replaceReady || not (isReady view) then
                    view <- Failed message)

    let startJob job =
        cancelCurrent ()

        let currentGeneration, cts =
            lock gate (fun () ->
                generation <- generation + 1
                let cts = new CancellationTokenSource()
                source <- Some cts
                busy <- true
                lastAttempt <- DateTimeOffset.UtcNow
                generation, cts)

        let guarded =
            async {
                try
                    do! job currentGeneration
                with
                | :? OperationCanceledException -> ()
                | ex -> fail currentGeneration false ex.Message
            }

        Async.Start(guarded, cts.Token)

    let fetchJob currentGeneration =
        async {
            let target = lock gate (fun () -> place)
            let! text = WeatherApi.getText client (WeatherApi.forecastUrl target)
            let forecast = WeatherApi.parseForecast target DateTimeOffset.UtcNow text
            Store.saveForecast text
            succeed currentGeneration None forecast
        }

    let searchJob city currentGeneration =
        async {
            let! geocode = WeatherApi.getText client (WeatherApi.geocodeUrl city)

            match WeatherApi.parsePlace geocode with
            | Some found ->
                Store.savePlace found
                let! text = WeatherApi.getText client (WeatherApi.forecastUrl found)
                let forecast = WeatherApi.parseForecast found DateTimeOffset.UtcNow text
                Store.saveForecast text
                succeed currentGeneration (Some found) forecast
            | None -> fail currentGeneration true ("No city found for \"" + city + "\".")
        }

    let dueAtLocked () =
        match view with
        | Ready _ when lastAttempt > DateTimeOffset.MinValue -> nextHalfHour lastAttempt
        | Ready _ -> DateTimeOffset.MinValue
        | _ -> lastAttempt + TimeSpan.FromSeconds 30.0

    member _.Place = lock gate (fun () -> place)
    member _.View = lock gate (fun () -> view)
    member _.IsBusy = lock gate (fun () -> busy)

    member this.Refresh() = startJob fetchJob

    member this.Search(city: string) =
        match city.Trim() with
        | "" -> ()
        | trimmed -> startJob (searchJob trimmed)

    member this.EnsureFresh() =
        let due =
            lock gate (fun () -> not busy && DateTimeOffset.UtcNow >= dueAtLocked ())

        if due then
            this.Refresh()

    /// Seconds until the next refresh; while a fetch is in flight this stays
    /// short so the frame loop notices its completion.
    member _.SecondsUntilRefresh() =
        lock gate (fun () ->
            if busy then
                1.0f
            else
                let remaining = (dueAtLocked () - DateTimeOffset.UtcNow).TotalSeconds
                float32 (max 0.5 remaining))

// ---------------------------------------------------------------------------
// Theme
// ---------------------------------------------------------------------------

module AppTheme =
    let apply (ui: Ui) =
        let mutable style = ui.Style
        style.RadiusControl <- 10.0f
        style.RadiusPanel <- 14.0f
        style.RadiusSurface <- 16.0f
        style.ControlSm <- 26.0f
        style.ControlMd <- 32.0f
        // Translucent surfaces over the blurred desktop: the alpha is what makes
        // the widget feel like a widget instead of an opaque window.
        style.[Token.Background] <- Color.Rgba 0x0A1220D9u
        style.[Token.Surface] <- Color.Rgba 0x141F33B3u
        style.[Token.SurfaceRaised] <- Color.Rgba 0x1B2A42A6u
        style.[Token.SurfaceMuted] <- Color.Rgba 0x0E172680u
        style.[Token.Foreground] <- Color.Rgb 0xEAF2FFu
        style.[Token.TextSecondary] <- Color.Rgb 0xA8B8CCu
        style.[Token.TextMuted] <- Color.Rgb 0x6F8199u
        style.[Token.Border] <- Color.Rgba 0x33455E99u
        style.[Token.BorderSubtle] <- Color.Rgba 0x24344C66u
        style.[Token.BorderStrong] <- Color.Rgb 0x4E6A8Cu
        style.[Token.Accent] <- Color.Rgb 0x5BD6FFu
        style.[Token.AccentStrong] <- Color.Rgb 0xA5F3FCu
        style.[Token.AccentSubtle] <- Color.Rgb 0x0E2A38u
        style.[Token.AccentForeground] <- Color.Rgb 0x03212Bu
        style.[Token.Hover] <- Color.Rgba 0xEAF2FF14u
        style.[Token.Active] <- Color.Rgba 0xEAF2FF26u
        style.[Token.Series1] <- Color.Rgb 0x5BD6FFu
        style.[Token.Series2] <- Color.Rgb 0xB69CFFu
        style.[Token.Series3] <- Color.Rgb 0xFFC46Bu
        style.[Token.Series4] <- Color.Rgb 0x7CF2C0u

// ---------------------------------------------------------------------------
// Widgets
// ---------------------------------------------------------------------------

let drawGlyph (ui: Ui) glyph size color align justify =
    use _ =
        ui.Box(Box(Width = Size.Fill, Height = Size.Fill, Align = align, Justify = justify))

    ui.Text(toUiText glyph, iconText size color)

let drawBar (ui: Ui) width height color =
    use _ =
        ui.Box(Box(Width = Size.Px width, Height = Size.Px height, Radius = height / 2.0f, Bg = color))

    ()

let drawFogLines (ui: Ui) (size: float32) =
    let height = max 1.5f (size * 0.08f)
    let gap = max 1.5f (size * 0.09f)
    use _ = ui.Box(Box(Width = Size.Fill, Height = Size.Fill, Align = Align.Center, Justify = Justify.End))
    use _ = ui.Column(Box(Dir = Dir.Column, Gap = gap, Align = Align.Center))
    drawBar ui (size * 0.62f) height Color.TextMuted
    drawBar ui (size * 0.4f) height Color.TextMuted

let drawFallingDrops (ui: Ui) (size: float32) (drops: bool) (color: Color) =
    let item = max 1.5f (size * (if drops then 0.085f else 0.14f))
    let dropHeight = max 3.0f (size * 0.2f)
    let gap = max 2.0f (size * 0.12f)
    use _ = ui.Box(Box(Width = Size.Fill, Height = Size.Fill, Align = Align.Center, Justify = Justify.End))
    use _ = ui.Row(Box(Dir = Dir.Row, Gap = gap, Align = Align.Center, Justify = Justify.Center))

    for _ in 1..3 do
        if drops then
            use _ =
                ui.Box(Box(Width = Size.Px item, Height = Size.Px dropHeight, Radius = item / 2.0f, Bg = color))

            ()
        else
            use _ =
                ui.Box(Box(Width = Size.Px item, Height = Size.Px item, Radius = item / 2.0f, Bg = color))

            ()

/// One stacked canvas draws every sky, so the hero and the hourly strip share
/// the same icon: sun or moon behind cloud, lines for fog, drops for rain and
/// flakes for snow, a bolt under the cloud for storms.
let drawWeatherGlyph (ui: Ui) (sky: Sky) (isDay: bool) (size: float32) =
    let orbGlyph = if isDay then Icons.Sun else Icons.Moon
    let orbColor = if isDay then Color.Warning else Color.Info
    use _ = ui.Box(Box(Dir = Dir.Stack, Width = Size.Px size, Height = Size.Px size))

    match sky with
    | Clear -> drawGlyph ui orbGlyph (size * 0.78f) orbColor Align.Center Justify.Center
    | Partly ->
        drawGlyph ui orbGlyph (size * 0.5f) orbColor Align.End Justify.Start
        drawGlyph ui Icons.Cloud (size * 0.72f) Color.TextSecondary Align.Start Justify.End
    | Cloudy -> drawGlyph ui Icons.Cloud (size * 0.82f) Color.TextSecondary Align.Center Justify.Center
    | Fog ->
        drawGlyph ui Icons.Cloud (size * 0.64f) Color.TextSecondary Align.Center Justify.Start
        drawFogLines ui size
    | Rain ->
        drawGlyph ui Icons.Cloud (size * 0.68f) Color.TextSecondary Align.Center Justify.Start
        drawFallingDrops ui size true Color.Accent
    | Snow ->
        drawGlyph ui Icons.Cloud (size * 0.68f) Color.TextSecondary Align.Center Justify.Start
        drawFallingDrops ui size false Color.Foreground
    | Storm ->
        drawGlyph ui Icons.Cloud (size * 0.64f) Color.TextSecondary Align.Center Justify.Start
        drawGlyph ui Icons.Zap (size * 0.48f) Color.Warning Align.Center Justify.End

let drawCityDrag (ui: Ui) (city: string) (country: string) compact =
    use _ =
        ui.TitleBarDragRegion(
            Box(
                Id = "widget-drag",
                Dir = Dir.Row,
                Gap = 4.0f,
                Align = Align.Center,
                Width = Size.Fill,
                Height = Size.Fill
            )
        )

    ui.Text(
        toUiText (truncate (if compact then 14 else 20) city),
        TextOpts(Font = Font.Medium, Size = (if compact then 11.0f else 13.0f), NoWrap = true)
    )

    if country.Length > 0 then
        ui.Text(
            toUiText (truncate (if compact then 10 else 14) country),
            TextOpts(Size = (if compact then 8.0f else 9.0f), Color = Color.TextMuted, NoWrap = true)
        )

let compactViewport (ui: Ui) =
    let struct (width, height) = ui.ViewportSize()
    width < 300.0f || height < 300.0f

type WidgetState() =
    let mutable unitIndex = 0

    member _.UnitIndex = unitIndex

    member _.DrawUnitButton(ui: Ui) =
        let label = if unitIndex = 0 then "°C" else "°F"
        let tip = if unitIndex = 0 then "Switch to °F" else "Switch to °C"

        if ui.Button(label, ButtonOpts(Size = ControlSize.Sm, Variant = ButtonVariant.Ghost, Tooltip = tip)) then
            unitIndex <- 1 - unitIndex

let drawLoading (ui: Ui) =
    use _ =
        ui.Box(
            Box(
                Dir = Dir.Column,
                Gap = 10.0f,
                Width = Size.Fill,
                Height = Size.Fill,
                Align = Align.Center,
                Justify = Justify.Center
            )
        )

    ui.Spinner 22.0f
    ui.Text("Reading the sky...", TextOpts(Size = 12.0f, Color = Color.TextSecondary))

let drawFailed (ui: Ui) (service: WeatherService) message =
    use _ =
        ui.Box(
            Box(
                Dir = Dir.Column,
                Gap = 10.0f,
                Width = Size.Fill,
                Height = Size.Fill,
                Align = Align.Center,
                Justify = Justify.Center
            )
        )

    ui.EmptyState("Weather unavailable", EmptyOpts(Description = message, Icon = Icons.Cloud))
    |> ignore

    let retry = ButtonOpts(Size = ControlSize.Sm, Variant = ButtonVariant.Ghost)

    if ui.Button("Try again", retry) then
        service.Refresh()

let drawTemperature (ui: Ui) (forecast: Forecast) unitIndex compact =
    ui.Text(
        toUiText (Fmt.temp unitIndex forecast.Current.TempC),
        TextOpts(Font = Font.Medium, Size = (if compact then 36.0f else 48.0f), Tabular = true)
    )

/// A glyph and its reading, right-aligned: the widget keeps the numbers.
let drawReading (ui: Ui) size glyph value =
    use _ =
        ui.Row(Box(Dir = Dir.Row, Gap = 3.0f, Align = Align.Center, Justify = Justify.End, Width = Size.Fill))

    ui.Text(toUiText glyph, iconText (size + 1.0f) Color.TextMuted)
    ui.Text(toUiText value, TextOpts(Size = size, Color = Color.TextSecondary, Tabular = true, NoWrap = true))

let drawReadings (ui: Ui) (forecast: Forecast) compact =
    let size = if compact then 8.0f else 9.0f

    use _ =
        ui.Column(
            Box(
                Dir = Dir.Column,
                Gap = (if compact then 3.0f else 4.0f),
                Width = Size.Px(if compact then 54.0f else 72.0f),
                Align = Align.End
            )
        )

    drawReading
        ui
        size
        Icons.Compass
        (Fmt.whole forecast.Current.WindKph
         + " "
         + Fmt.compass forecast.Current.WindDegrees)

    drawReading ui size Icons.Percent (Fmt.percent forecast.Current.Humidity)
    drawReading ui size Icons.Cloud (Fmt.rain forecast.Current.PrecipMm)

let drawConditionBlock (ui: Ui) (forecast: Forecast) unitIndex compact =
    let todayHigh, todayLow =
        forecast.Days
        |> Array.tryHead
        |> Option.map (fun day -> day.MaxC, day.MinC)
        |> Option.defaultValue (forecast.Current.TempC, forecast.Current.TempC)

    use _ = ui.Column(Box(Width = Size.Fill))
    drawTemperature ui forecast unitIndex compact

    use _ = ui.Row(Box(Gap = 4f, Wrap = true, Align = Align.Center))

    ui.Text(
        toUiText (Conditions.label forecast.Current.Code),
        TextOpts(Font = Font.Medium, Size = (if compact then 9.0f else 11.0f), NoWrap = true)
    )

    ui.Text(
        toUiText (Fmt.temp unitIndex todayHigh + " / " + Fmt.temp unitIndex todayLow),
        TextOpts(Size = (if compact then 8.0f else 9.0f), Color = Color.TextMuted, Tabular = true, NoWrap = true)
    )

let drawCurrent (ui: Ui) (forecast: Forecast) (state: WidgetState) compact =
    use _ =
        ui.Row(
            Box(
                Dir = Dir.Row,
                Gap = (if compact then 8.0f else 14.0f),
                PadX = 6f,
                Align = Align.Center,
                Width = Size.Fill
            )
        )

    drawWeatherGlyph ui (Conditions.ofCode forecast.Current.Code) forecast.Current.IsDay (if compact then 36.0f else 48.0f)
    drawConditionBlock ui forecast state.UnitIndex compact
    drawReadings ui forecast compact

/// A smooth Catmull-Rom sparkline mapped across the six forecast columns. The
/// canvas sits behind the cells, so the readings stay on top of the trend.
let drawTrend (ui: Ui) (rect: RectF) (values: float[]) (count: int) =
    if count >= 2 then
        let mutable lo = values.[0]
        let mutable hi = values.[0]

        for i in 1 .. count - 1 do
            lo <- min lo values.[i]
            hi <- max hi values.[i]

        let span = hi - lo
        let pad = 5.0f
        let top = rect.Y + pad
        let bottom = rect.Y + rect.H - pad
        let mid = (top + bottom) * 0.5f

        let yOf (value: float) =
            if span < 0.1 then
                mid
            else
                let t = float32 ((value - lo) / span)
                bottom - t * (bottom - top)

        let gap = 2.0f
        let columnWidth = (rect.W - gap * 5.0f) / 6.0f

        let xOf (column: int) =
            rect.X + float32 column * (columnWidth + gap) + columnWidth * 0.5f

        let color = ui.TokenColor(Token.Accent).WithAlpha(0.18f)
        let mutable prevX = xOf 0
        let mutable prevY = yOf values.[0]

        for i in 0 .. count - 2 do
            let p0 = yOf values.[max 0 (i - 1)]
            let p1 = yOf values.[i]
            let p2 = yOf values.[i + 1]
            let p3 = yOf values.[min (count - 1) (i + 2)]
            let x1 = xOf i
            let x2 = xOf (i + 1)
            let steps = 8

            for step in 1 .. steps do
                let t = float32 step / float32 steps
                let t2 = t * t
                let t3 = t2 * t

                let y =
                    0.5f
                    * (2.0f * p1
                       + (-p0 + p2) * t
                       + (2.0f * p0 - 5.0f * p1 + 4.0f * p2 - p3) * t2
                       + (-p0 + 3.0f * p1 - 3.0f * p2 + p3) * t3)

                let clamped = max top (min bottom y)
                let x = x1 + (x2 - x1) * t
                ui.DrawLine(prevX, prevY, x, clamped, 1.4f, color)
                prevX <- x
                prevY <- clamped

/// Holds the latest six values for one forecast strip and exposes a stable
/// painter delegate, so the canvas does not allocate a callback each frame.
type TrendCurve() =
    let values = Array.zeroCreate<float> 6
    let mutable count = 0
    let paint (ui: Ui) (rect: RectF) = drawTrend ui rect values count
    let painter = PaintFn(paint)

    member _.Painter = painter

    member _.SetHours(hours: HourPoint[]) =
        count <- min values.Length hours.Length

        for i in 0 .. count - 1 do
            values.[i] <- hours.[i].TempC

    member _.SetUpcomingDays(days: DayPoint[]) =
        count <- max 0 (min values.Length (days.Length - 1))

        for i in 0 .. count - 1 do
            values.[i] <- days.[i + 1].MaxC

let private hourlyTrend = TrendCurve()
let private dailyTrend = TrendCurve()

let drawHourCell (ui: Ui) (hour: HourPoint) unitIndex compact =
    use _ =
        ui.Column(
            Box(Dir = Dir.Column, Gap = (if compact then 1.0f else 3.0f), Align = Align.Center, Width = Size.Fill)
        )

    ui.Text(
        toUiText hour.Label,
        TextOpts(Size = (if compact then 7.0f else 8.0f), Color = Color.TextMuted, NoWrap = true)
    )

    drawWeatherGlyph
        ui
        (Conditions.ofCode hour.Code)
        hour.IsDay
        (if compact then 17.0f else 19.0f)

    ui.Text(
        toUiText (Fmt.temp unitIndex hour.TempC),
        TextOpts(Font = Font.Medium, Size = (if compact then 9.0f else 11.0f), Tabular = true)
    )

let drawHourly (ui: Ui) (forecast: Forecast) unitIndex compact =
    hourlyTrend.SetHours forecast.Hours

    use _ = ui.Box(Box(Id = "hour-forecast", Dir = Dir.Stack, Width = Size.Fill))
    ui.Canvas(toUiText "hour-trend", Size.Fill, Size.Fill, hourlyTrend.Painter)
    |> ignore

    use _ =
        ui.Box(
            Box(
                Id = "hour-strip",
                Dir = Dir.Grid,
                Columns = 6,
                MinColumnWidth = (if compact then 26.0f else 28.0f),
                Gap = 2.0f,
                Width = Size.Fill
            )
        )

    for i in 0 .. min 6 forecast.Hours.Length - 1 do
        drawHourCell ui forecast.Hours.[i] unitIndex compact

let drawDayCell (ui: Ui) (day: DayPoint) unitIndex compact =
    use _ =
        ui.Column(
            Box(Dir = Dir.Column, Gap = (if compact then 1.0f else 3.0f), Align = Align.Center, Width = Size.Fill)
        )

    ui.Text(
        toUiText day.Label,
        TextOpts(Size = (if compact then 7.0f else 8.0f), Color = Color.TextMuted, NoWrap = true)
    )

    drawWeatherGlyph ui (Conditions.ofCode day.Code) true (if compact then 17.0f else 19.0f)

    use _ =
        ui.Row(Box(Dir = Dir.Row, Gap = 2.0f, Align = Align.Center, Justify = Justify.Center, Width = Size.Fill))

    ui.Text(
        toUiText (Fmt.temp unitIndex day.MaxC),
        TextOpts(
            Font = Font.Medium,
            Size = (if compact then 8.0f else 10.0f),
            Tabular = true,
            NoWrap = true
        )
    )

    ui.Text(
        toUiText (Fmt.temp unitIndex day.MinC),
        TextOpts(
            Size = (if compact then 7.0f else 9.0f),
            Color = Color.TextMuted,
            Tabular = true,
            NoWrap = true
        )
    )

let drawDaily (ui: Ui) (forecast: Forecast) unitIndex compact =
    dailyTrend.SetUpcomingDays forecast.Days

    use _ = ui.Box(Box(Id = "day-forecast", Dir = Dir.Stack, Width = Size.Fill))
    ui.Canvas(toUiText "day-trend", Size.Fill, Size.Fill, dailyTrend.Painter)
    |> ignore

    use _ =
        ui.Box(
            Box(
                Id = "day-strip",
                Dir = Dir.Grid,
                Columns = 6,
                MinColumnWidth = (if compact then 26.0f else 28.0f),
                Gap = 2.0f,
                Width = Size.Fill
            )
        )

    for i in 1 .. min 6 (forecast.Days.Length - 1) do
        drawDayCell ui forecast.Days.[i] unitIndex compact

/// The header is the window's drag handle; the close button appears only while
/// the window has focus, like a widget that shows its chrome only when active.
let drawHeader (ui: Ui) (place: Place) (state: WidgetState) compact =
    use _ =
        ui.Row(
            Box(
                Dir = Dir.Row,
                Gap = 4.0f,
                Align = Align.Center,
                Width = Size.Fill,
                Height = Size.Px(if compact then 26.0f else 30.0f)
            )
        )

    drawCityDrag ui place.Name place.Country compact
    state.DrawUnitButton ui

    if ui.IsWindowFocused then
        ui.TitleBarButton WindowButton.Close

let drawWidget (ui: Ui) (service: WeatherService) (state: WidgetState) =
    let compact = compactViewport ui

    use _ =
        ui.Column(Box(Id = "weather-frame", Width = Size.Fill, Height = Size.Fill, PadLeft = 6.0f, PadBottom = 6f))

    drawHeader ui service.Place state compact

    match service.View with
    | Loading -> drawLoading ui
    | Failed message -> drawFailed ui service message
    | Ready forecast ->
        ui.MarkReady()

        use _ =
            ui.Column(
                Box(
                    Dir = Dir.Column,
                    Width = Size.Fill,
                    Height = Size.Fill,
                    Justify = Justify.Center,
                    Gap = (if compact then 6.0f else 14.0f)
                )
            )

        drawCurrent ui forecast state compact
        drawHourly ui forecast state.UnitIndex compact
        drawDaily ui forecast state.UnitIndex compact

// ---------------------------------------------------------------------------
// Dashboard
// ---------------------------------------------------------------------------

type Dashboard(service: WeatherService) =
    let placement = WindowPlacementStore Store.windowPath
    let state = WidgetState()

    let options =
        CuiAppOptions(
            Title = "Weather",
            Width = 220,
            Height = 145,
            MinWidth = 220,
            MinHeight = 145,
            Theme = Theme.Dark,
            Accent = Accent.Blue,
            Renderer = Renderer.Software,
            CustomTitleBar = true,
            Backdrop = Backdrop.BlurAlways,
            Placement = placement.Placement
        )

    member _.Options = options

    member _.Draw(ui: Ui) =
        placement.Observe ui
        AppTheme.apply ui

        if ui.KeyPressed Key.Escape then
            ui.Window |> Option.ofObj |> Option.iter (fun window -> window.RequestClose())

        service.EnsureFresh()

        drawWidget ui service state

        ui.RequestWakeup(service.SecondsUntilRefresh())

// ---------------------------------------------------------------------------
// Entry
// ---------------------------------------------------------------------------

let initialPlace = Store.loadPlace () |> Option.defaultValue Store.defaultPlace

let initialView =
    match Store.loadForecast () with
    | Some(text, updated) ->
        try
            Ready(WeatherApi.parseForecast initialPlace updated text)
        with _ ->
            Loading
    | None -> Loading

let service = WeatherService(initialPlace, initialView)
let dashboard = Dashboard(service)

CuiApp.Run(dashboard.Options, DrawFn(fun ui -> dashboard.Draw ui)) |> ignore
