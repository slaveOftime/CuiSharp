// #:project ../src/CuiSharp/CuiSharp.csproj
#:package CuiSharp@0.6.0-preview.*

// ---------------------------------------------------------------------------
// Shaders — the same box, shaded nine ways.
//
//   run      dotnet run shader.cs
//   ship     dotnet publish shader.cs -c Release -p:DebugType=none -o .
//            (add -p:CuiSharpHeadless=true to publish a build `dotnet cui` can drive)
//
//   iterate  dotnet cui png shot.png -p shader.cs --size 1200x800
//            dotnet cui click Acrylic -p shader.cs    pick a material, print the frame
//            dotnet cui dwell 3 -p shader.cs          frames per second, and what they cost
//            dotnet cui docs read rendering           how a frame becomes pixels
//
// CUI has no shader language to bind: shapes become vertices of one format and one program fills
// them. That program is worth reading, because it says what a material can be here — src/render/
// cui_render_gl.c, mirrored in cui_render_sw.c and in the Vulkan SPIR-V: a signed-distance rounded
// rect, an analytic Gaussian for shadow, an 8x8 Bayer cell for dither, premultiplied over-blending
// and nothing else. No additive light, no render target to bend, and no way to add a mode — so the
// render target is a float grid in managed memory, and additive light is whatever lands on it first.
//
// So the shading lives where a shader would, and the renderer is used the way a framebuffer is:
//
//   Room       an analytic function of a point — sky, a horizon, a floor in perspective, two
//              spheres lit by the same lamp. It is solved once per box into a grid, and once again
//              blurred, which is what lets a pane look at the world along a bent ray without solving
//              the world again: the backdrop, the refraction and the reflection are fetches from one
//              grid, so they cannot disagree, and a frost costs a mix rather than a hundred samples.
//   Shade()    steps the box in cells small enough to resolve the corner, and for each one asks the
//              material for a normal and a reflectance, then solves it: Lambert with wrap for
//              diffuse, GGX with Schlick Fresnel and Smith visibility for the mirror, hemispherical
//              ambient from the sky above and the floor below, Beer-Lambert absorption along the
//              path light takes through the material, and the silhouette anti-aliased from the same
//              signed distance the GPU shader reads.
//   DrawShadow the renderer's Gaussian, which on a small rounded box is a radial falloff: the only
//              soft light available, used for halos, bloom, penumbrae and caustics.
//
// One lamp lights everything, and it is the pointer: specular lobes, penumbrae, caustics, horizon
// seams and sphere terminators all move together, which is the difference between nine colour
// schemes and nine materials. A translucent box samples that grid along a refracted ray — displaced
// by the surface tilt, which is why a pane bends the picture hardest at its rim, enlarged by the
// power of the pane, parted per channel where the glass has any dispersion at all, and eased toward
// the blurred copy of itself where the surface is etched.
//
// Read top to bottom: the window, the material table, the nine surface functions, then the
// rasterizer at the bottom — the room, the shading and the math they share.
// ---------------------------------------------------------------------------

// The properties below are what make `dotnet publish shader.cs -c Release -o .` leave one native
// executable beside this file, with no .NET on the target.
#:property PublishAot=true
#:property OutputType=WinExe
#:property ApplicationIcon=shader.ico
#:property OptimizationPreference=Size
#:property InvariantGlobalization=true
#:property StripSymbols=true

using CuiSharp;

ShaderApp app = new();
return CuiApp.Run(app.Options, app.Draw);

// ---------------------------------------------------------------------------
// The window: the chosen material filling a stage, the tiles to pick from, and the one lamp and
// the dials every surface reads.
// ---------------------------------------------------------------------------

internal sealed class ShaderApp
{
    /// <summary>
    /// A material: its name, the sentence that says what it does to light, and its surface function.
    /// Surfaces are static methods, so one delegate exists per material for the whole run: shading a
    /// box costs float maths and a rectangle per point rather than a closure per frame.
    /// </summary>
    private readonly record struct Material(string Name, string Recipe, PaintFn Paint);

    private static readonly Material[] Materials =
    [
        new("Window glass",
            "A polished dielectric at IOR 1.52, so 4% of the room comes back off the front face " +
            "head-on and nearly all of it where the pane turns away — that curve is why the rim is " +
            "bright and the middle is clear. What arrives through it is the room sampled along a " +
            "bent ray: a flat face shifts the picture a little, the rounded edge shifts it a lot, " +
            "and the rim therefore drags and magnifies what is behind it. Absorption is Beer-Lambert " +
            "along the real path length, so the tint deepens where the glass is thickest, and the " +
            "light it does not reflect is thrown on the floor beyond as a caustic.",
            Glass),
        new("Frosted acrylic",
            "The same transmission with the etch in the way: the room is solved twice for every box, " +
            "once as it is and once blurred, and a frosted point takes a little of each. That is what " +
            "an etched sheet does to a picture, and it makes the cost of the blur independent of how " +
            "far the frost reaches. " +
            "The dye is not painted on either — absorption runs off the path length, so the rim is " +
            "the most saturated part of the panel and the middle the clearest, and light that enters " +
            "an edge comes out of it dyed. The caustic below carries the colour with it.",
            Acrylic),
        new("Brushed steel",
            "A conductor, so there is no diffuse term at all and the mirror is the colour of the " +
            "alloy rather than of the lamp. The height field is a thousand parallel grooves, which " +
            "tilt the normal across the grain and never along it — and a GGX lobe solved over that " +
            "normal field comes out stretched into a band without one line of code about " +
            "anisotropy. The room still reflects with enough direction left in it to show a horizon, " +
            "sharp rather than soft, and it sits where the lamp says it must: move the pointer and " +
            "the seam travels with it.",
            Metal),
        new("Neon",
            "A source rather than a surface. Gas in a tube: the core is close to white and the colour " +
            "appears only as the light leaves through the glass, so emission is strongest on the axis " +
            "and the haze around it is the accent, twice — once wide for the air, once tight for the " +
            "glass. Each side of the bend glows in proportion to how much of it faces the eye, " +
            "because a tube turning away shows less of itself, and the whole thing flickers on a hash " +
            "of the frame rather than on a sine. The plate under it is a dark dielectric mirroring " +
            "all of it.",
            Neon),
        new("Matte plastic",
            "The baseline: diffuse only. Light wraps past the terminator instead of stopping dead, " +
            "because a rough face scatters some of what it receives sideways; the mirror is the 4% a " +
            "dielectric owes head-on, spread so wide and weak that it reads as a lift rather than a " +
            "highlight. Ambient occlusion darkens the four corners, where the box hides the room from " +
            "itself, and grain at two percent keeps the flat faces from reading as vector art.",
            Matte),
        new("Emboss",
            "Paper pushed up, not ink laid down. The albedo is the room's own colour sampled at the " +
            "point being shaded, so the sheet carries straight through the shape, and all the box " +
            "adds is slope: a bevel that rises from the page over a few points and a face left " +
            "nearly flat. Solve Lambert over that and the wall facing the lamp is bright, the wall " +
            "facing away is dark, and there is no border, no shadow and no ink anywhere. Walk the " +
            "lamp around the box and the relief turns inside out, exactly as it does in a photograph.",
            Emboss),
        new("Hologram",
            "Emitting film in a beam, so there is no diffuse term to speak of and alpha carries " +
            "brightness instead of covering anything up. Two line sets tilted opposite ways beat " +
            "against each other and against the pixel grid, which is the shimmer every projected " +
            "image has; one band slips sideways on a hash of the clock, because a real one always has " +
            "a line that is late; the cone below the frame is light the air has to scatter on its way " +
            "up. Nothing here is opaque, and the box lights the room rather than hiding it.",
            Hologram),
        new("Carbon fibre",
            "Twill as geometry rather than as a print: the height field is bundles lying alternately " +
            "at plus and minus forty-five degrees, rounded across their width and floating one above " +
            "the other, and the normals come from that. Fibre is nearly black, faintly conducting and " +
            "happily anisotropic. Over the whole of it a clear coat — a second, sharper dielectric " +
            "lobe at IOR 1.5 — which is what makes automotive carbon wet, and it takes its horizon " +
            "and its lamp from the same room as every other material here.",
            Carbon),
        new("Anodised titanium",
            "Colour with no pigment in it. Anodising grows a transparent oxide film, and light " +
            "bouncing off its two faces interferes: a wavelength is reinforced or cancelled by how " +
            "many of it fit into the round trip. Each point therefore solves that at 650, 550 and 450 " +
            "nanometres and the answer is the colour — bands, sequence and all, including the " +
            "magenta-gold-cyan run no palette invents. The film's thickness follows the surface and " +
            "the path shortens as the view tilts, so the spectrum slides toward blue at the rim, as " +
            "it does on a wing.",
            Iridium),
    ];

    private float _gloss = 70;
    private float _corner = 50;
    private float _weight = 55;
    private float _tint = 55;
    private float _detail = 55;
    private float _lamp = 55;
    private int _stage;
    private bool _animate = true;
    private bool _wallpaper = true;

    public CuiAppOptions Options { get; } = new()
    {
        Title = "shaders",
        Width = 1080,
        Height = 660,
        MinWidth = 760,
        MinHeight = 520,
        // Dark and violet: a shading model wants a room dim enough that one lamp matters.
        Theme = Theme.Dark,
        Accent = Accent.Violet,
        Backdrop = Backdrop.Window,
        LiveAttach = true,
    };

    public void Draw(Ui ui)
    {
        // The dials and the lamp travel to the painters through per-id storage: paint runs after the
        // whole frame is built, so a surface function gets the point it was asked about and nothing
        // captured.
        (float X, float Y) pointer = ui.MousePosition;
        ui.State<Dials>("dials")[0] = new Dials
        {
            Gloss = _gloss / 100f,
            Corner = _corner / 100f,
            Weight = _weight / 100f,
            Tint = _tint / 100f,
            Detail = _detail / 100f,
            LampHeight = _lamp / 100f,
            LampX = pointer.X,
            LampY = pointer.Y,
            Lit = ui.WantsMouse ? 1f : 0f,
            Wallpaper = _wallpaper ? 1f : 0f,
        };

        bool keepClear = ui.Window?.Backdrop is Backdrop.Window or Backdrop.Sidebar or Backdrop.BlurAlways
            or Backdrop.Popover or Backdrop.Translucent;
        using (ui.Column(new Box
        {
            Gap = 12,
            Width = Size.Fill,
            Height = Size.Fill,
            Pad = 16,
            Bg = ui.IsWindowFocused || keepClear ? Color.Transparent : Color.Background,
        }))
        {
            Header(ui);
            using (ui.Row(new Box { Gap = 12, Width = Size.Fill, Height = Size.Fill }))
            {
                Stage(ui);
                Side(ui);
            }
        }

        if (_animate)
        {
            // The lamp walks when nothing is holding it, so the frame asks for another.
            ui.RequestWakeup(1f / 60f);
        }
    }

    private void Header(Ui ui)
    {
        using (ui.Row(new Box { Gap = 12, Width = Size.Fill, Align = Align.Center }))
        {
            ui.Heading("Shaders", 1);
            ui.Text("one lamp, nine surfaces", new TextOpts { Color = Color.TextMuted, Width = Size.Fill });
            if (ui.Button("Toggle theme", new ButtonOpts { Icon = Icons.Sun }))
            {
                ui.ToggleTheme();
            }
        }
    }

    /// <summary>
    /// The chosen material at full size, with the text that says what it does to light. The canvas is
    /// the last child of the column so it takes what the two texts leave, which is the one layout rule
    /// a stage full of drawing has to respect.
    /// </summary>
    private void Stage(Ui ui)
    {
        Material material = Materials[_stage];
        using (ui.Column(new Box
        {
            Gap = 10,
            Width = Size.Grow(1),
            Height = Size.Fill,
            Pad = 14,
            Bg = Color.SurfaceMuted,
            Radius = ui.Style.RadiusSurface,
        }))
        {
            ui.Text(material.Name, new TextOpts { Font = Font.Medium, Size = ui.Style.TextLg });
            ui.Text(material.Recipe, new TextOpts { Color = Color.TextMuted, Width = Size.Fill });
            ui.Canvas("stage", Size.Fill, Size.Fill, material.Paint);
        }
    }

    /// <summary>The picker, the lamp and the dials, in a column that scrolls when the window does not.</summary>
    private void Side(Ui ui)
    {
        using (ui.Column(new Box { Gap = 12, Width = Size.Px(306), Height = Size.Fill }))
        {
            using (ui.Scroll(new ScrollOpts { Id = "picker", Width = Size.Fill, Height = Size.Fill, Gap = 8, Pad = 14, FadeEdges = true }))
            {
                ui.Text("Nine surfaces", new TextOpts { Font = Font.Medium });
                using (ui.Box(new Box { Dir = Dir.Grid, Columns = 2, Gap = 8, Width = Size.Fill }))
                {
                    for (int i = 0; i < Materials.Length; i++)
                    {
                        using (ui.Column(new Box { Gap = 4, Width = Size.Fill }))
                        {
                            CanvasResult tile = ui.Canvas(Materials[i].Name, Size.Fill, Size.Px(64), Materials[i].Paint);
                            if (tile.Hovered)
                            {
                                ui.Cursor = Cursor.Hand;
                            }

                            if (tile.Clicked)
                            {
                                _stage = i;
                            }

                            if (i == _stage)
                            {
                                ui.DrawRect(tile.Rect, Color.Transparent, Color.Accent, 2f, ui.Style.RadiusControl);
                            }

                            ui.Text(Materials[i].Name, new TextOpts
                            {
                                Size = ui.Style.TextXs,
                                Color = i == _stage ? Color.Accent : Color.TextMuted,
                                NoWrap = true,
                            });
                        }
                    }
                }

                ui.Separator();
                ui.Text("The lamp", new TextOpts { Font = Font.Medium });
                ui.Text("Drag it over a box: every material on this page answers to that one light.",
                    new TextOpts { Color = Color.TextMuted, Size = ui.Style.TextXs });
                ui.Slider("Height", ref _lamp, 0, 100, new SliderOpts { ShowValue = true });
                ui.Text("The material", new TextOpts { Font = Font.Medium });
                ui.Slider("Gloss", ref _gloss, 0, 100, new SliderOpts { ShowValue = true });
                ui.Slider("Corner", ref _corner, 0, 100, new SliderOpts { ShowValue = true });
                ui.Slider("Weight", ref _weight, 0, 100, new SliderOpts { ShowValue = true });
                ui.Slider("Tint", ref _tint, 0, 100, new SliderOpts { ShowValue = true });
                ui.Slider("Detail", ref _detail, 0, 100, new SliderOpts { ShowValue = true });
                ui.Switch("Animate", ref _animate, new CheckOpts { Description = "let the lamp walk" });
                ui.Switch("Wallpaper", ref _wallpaper, new CheckOpts { Description = "the room behind" });
            }
        }
    }

    // ---------------------------------------------------------------------------
    // The nine surface functions. Each is asked about one point of one box and answers with a normal
    // and a reflectance; Shade() solves them. Nothing here draws except the last two, which spend a
    // Gaussian or two on light that has to fall outside the box.
    // ---------------------------------------------------------------------------

    private static void Glass(Ui ui, RectF box)
    {
        Raster r = Raster.Begin(ui, box);
        Shade(ui, in r, GlassSurface);
        Caustic(ui, in r, r.Room.Glass, 1f);
    }

    private static void GlassSurface(float u, float v, float x, float y, float d, float gx, float gy, ref Shading s)
    {
        // A pane is dished a degree over its face and turns up at the lip. Both come out of the same
        // signed distance, and it is the lip's slope that drags the room sideways.
        Face(ref s, gx * Lip(d), gy * Lip(d));
        Radial(u, v, 0.07f, ref s);
        s.Diffuse = Lin.Black;
        s.Mirror = Lin.White;
        s.F0 = 0.04f;
        s.Rough = 0.02f + 0.26f * (1f - RoomOf.Gloss);
        s.Glass = 1f;
        s.Depth = 0.3f + 4.5f * Rim(d);               // the path lengthens where the glass thickens
        s.Absorb = RoomOf.Glass;
        s.Disperse = 0.15f;
        // Blur and dispersion are not the same fault and must not share a sample: a polished pane is
        // sharp in every channel and parts them only at the rim, where the path is long.
        s.Scatter = 0f;
        s.Magnify = 1.1f;
        s.EdgeGlow = 1f;
    }

    private static void Acrylic(Ui ui, RectF box)
    {
        Raster r = Raster.Begin(ui, box);
        Shade(ui, in r, AcrylicSurface);
        Caustic(ui, in r, RoomOf.Dye, 1f);
    }

    private static void AcrylicSurface(float u, float v, float x, float y, float d, float gx, float gy, ref Shading s)
    {
        Face(ref s, gx * Lip(d) * 0.8f, gy * Lip(d) * 0.8f);
        s.Diffuse = RoomOf.Dye * 0.12f;
        s.Mirror = Lin.White;
        s.F0 = 0.042f;
        s.Rough = 0.25f + 0.35f * (1f - RoomOf.Gloss);
        s.Glass = 1f;
        s.Depth = 0.5f + 2.4f * Rim(d);
        s.Absorb = RoomOf.Dye;
        s.Disperse = 0.08f;
        // Etched: the ray leaves in every nearby direction, so the room arrives as a disc of samples.
        s.Scatter = 0.014f + 0.04f * (1f - RoomOf.Gloss);
        s.Magnify = 1.1f;
        s.EdgeGlow = 0.7f;
        s.Grain = 0.5f;
    }

    private static void Metal(Ui ui, RectF box)
    {
        Raster r = Raster.Begin(ui, box);
        Shade(ui, in r, MetalSurface);
    }

    private static void MetalSurface(float u, float v, float x, float y, float d, float gx, float gy, ref Shading s)
    {
        // The brush: grooves along the grain, so the normal tilts across them and never along them.
        // A lobe solved over that is stretched into a band by the geometry, not by a trick. Their pitch
        // is in points, and nothing is finer than a cell or it shimmers instead of brushing.
        float fine = (Noise(y * 0.34f, x * 0.008f) - 0.5f) * 0.55f;
        float coarse = (Noise(y * 0.05f, 1.7f) - 0.5f) * 0.14f;
        Face(ref s, gx * Lip(d), fine + coarse + gy * Lip(d));
        s.Diffuse = Lin.Black;                        // a conductor scatters nothing diffusely
        s.Mirror = RoomOf.Steel * 0.75f;                // and reflects in the colour of the alloy
        s.F0 = 1f;
        s.Metal = 1f;
        s.Rough = 0.18f + 0.34f * (1f - RoomOf.Gloss) + 0.05f * fine;
        // Ground, not polished: a brushed plate has no bevel worth a hairline.
        s.EdgeGlow = 0f;
    }

    private static void Neon(Ui ui, RectF box)
    {
        Raster r = Raster.Begin(ui, box);
        Shade(ui, in r, NeonSurface);

        // The bloom is light outside the box, so it cannot come out of the shading loop: the
        // renderer's Gaussian over a wide flat rect is the shape of a source, twice at two sizes.
        Color gas = RoomOf.Gas.Swatch;
        Glow(ui, r.CentreX, r.CentreY, r.Pane.W * 1.05f, r.Pane.H * 1.05f, gas.WithAlpha(0.13f), r.Min * 0.30f);
        Glow(ui, r.CentreX, r.CentreY, r.Pane.W * 0.9f, r.Pane.H * 0.9f, gas.WithAlpha(0.16f), r.Min * 0.12f);
        Caustic(ui, in r, RoomOf.Gas * 1.4f, 1.6f);
    }

    private static void NeonSurface(float u, float v, float x, float y, float d, float gx, float gy, ref Shading s)
    {
        // The plate first: a dark dielectric varnished over the tube, so it mirrors the thing it
        // carries and the room above it.
        Face(ref s, gx * Lip(d) * 0.6f, gy * Lip(d) * 0.6f);
        s.Diffuse = RoomOf.Carbons * 0.5f;
        s.Mirror = Lin.White;
        s.F0 = 0.05f;
        s.Rough = 0.08f + 0.18f * (1f - RoomOf.Gloss);
        s.Grain = 0.1f;

        // Then the tube: a torus running the perimeter, bright on its axis and colour on the way out.
        float bore = 0.011f + 0.009f * RoomOf.Tint;
        float wall = MathF.Abs(-d / RoomOf.Min - bore * 0.5f) / bore;
        if (wall >= 1f)
        {
            return;
        }

        float core = 1f - wall;
        // A bent tube shows less of itself at the bends, and gas at the centre of a long run is
        // brighter than gas around a corner.
        float facing = 0.6f + 0.4f * MathF.Abs(gy);
        // A tube on a failing ball hums on a hash of the frame rather than on a sine, and the whole
        // fixture follows it, plate reflections and all.
        float hum = 0.88f + 0.12f * Hash(3, (int)(RoomOf.Time * 30f));
        s.Emit = Lin.Lerp(RoomOf.Gas, Lin.White, core * core * 0.9f) * (0.4f + 2.6f * core * core) * facing * hum;
        s.Glass = 0.6f;
        s.Depth = 0.2f + 1.2f * wall;
        s.Absorb = RoomOf.Glass;
        s.Rough = 0.04f;
    }

    private static void Matte(Ui ui, RectF box)
    {
        Raster r = Raster.Begin(ui, box);
        Shade(ui, in r, MatteSurface);
    }

    private static void MatteSurface(float u, float v, float x, float y, float d, float gx, float gy, ref Shading s)
    {
        // A moulding: a generous lip, a flat face, and a surface nowhere perfectly smooth. That last
        // part is the roughness variation, which belongs on the lobe and not on the normal.
        Face(ref s, gx * Lip(d) * 1.2f, gy * Lip(d) * 1.2f);
        // A moulding is crowned, and the crown is the only thing on a matte face with a direction: its
        // light is a gradient across the panel rather than a spot on it.
        Radial(u, v, 0.32f, ref s);
        s.Diffuse = RoomOf.Plastic;
        s.Mirror = Lin.White;
        s.F0 = 0.06f;
        s.Rough = 0.62f;
        s.Wrap = 0.22f;                               // light gets past the terminator on a rough face
        s.Grain = 0.9f;
        s.Occlude = Corner(u, v);                     // the corners see less of the room
    }

    private static void Emboss(Ui ui, RectF box)
    {
        Raster r = Raster.Begin(ui, box);
        Shade(ui, in r, EmbossSurface);
    }

    private static void EmbossSurface(float u, float v, float x, float y, float d, float gx, float gy, ref Shading s)
    {
        // The sheet continuing: the albedo is the room at this point, and the box adds only slope — a
        // bevel rising over a few points, then a face left almost flat.
        float bevel = MathF.Max(3f, 0.035f * RoomOf.Min);
        float slope = d > -bevel ? (1f + d / bevel) * 0.9f : 0f;
        Face(ref s, gx * slope, gy * slope);
        s.Diffuse = Sample(x, y, 0f);
        s.Mirror = Lin.White;
        s.F0 = 0.05f;
        s.Rough = 0.8f;
        s.Wrap = 0.35f;
        s.Grain = 1.4f;
        s.Occlude = 0.3f * (1f - slope);
        s.Cast = 0f;                                  // the page is what it lies on
    }

    private static void Hologram(Ui ui, RectF box)
    {
        Raster r = Raster.Begin(ui, box);
        Shade(ui, in r, HologramSurface);

        // The cone: light the air has to scatter on its way up to the film, so it belongs outside the
        // shading loop and below the box.
        Color gas = RoomOf.Gas.Swatch;
        float step = MathF.Max(6f, r.Pane.W / 40f);
        float source = r.Frame.X + r.Frame.W * (0.5f - 0.25f * r.Light);
        for (float x = r.Pane.X; x <= r.Pane.X + r.Pane.W; x += step)
        {
            float t = (x - r.Pane.X) / MathF.Max(1f, r.Pane.W);
            ui.DrawLine(source + (x - source) * 0.35f, r.Frame.Y + r.Frame.H, x, r.Pane.Y + r.Pane.H,
                1.5f, gas.WithAlpha(0.11f * (0.25f + 0.75f * MathF.Sin(t * MathF.PI))));
        }

        Glow(ui, source, r.Frame.Y + r.Frame.H, r.Pane.W * 0.4f, 5f, gas.WithAlpha(0.28f), 16f);
    }

    private static void HologramSurface(float u, float v, float x, float y, float d, float gx, float gy, ref Shading s)
    {
        // No diffuse, no mirror worth the word: an emitting film. Brightness is the scan pattern, and
        // alpha carries it, so the room shows wherever the film is not putting light out.
        float px = v * RoomOf.Min;
        float lines = 0.5f + 0.5f * MathF.Sin((px + u * 4f) * 1.6f);
        float beat = 0.5f + 0.5f * MathF.Sin((px - u * 6f) * 1.1f + (float)RoomOf.Time * 1.3f);
        float late = v < 0.03f * Hash(0, (int)(RoomOf.Time * 2f)) ? 1.4f : 0f;
        float gas = 0.14f + 0.42f * lines * lines + 0.3f * beat * beat + late;

        Face(ref s, 0f, 0f);
        s.Diffuse = Lin.Black;
        s.Mirror = Lin.White;
        s.F0 = 0.02f;
        s.Rough = 0.5f;
        s.Emit = RoomOf.Gas * gas * (0.75f + 0.15f * Hash(1, (int)(RoomOf.Time * 24f)));
        s.Alpha = Math.Clamp(0.3f + 0.6f * gas + 0.25f * Rim(d), 0.12f, 0.96f);
        s.Cast = 0.1f;
    }

    private static void Carbon(Ui ui, RectF box)
    {
        Raster r = Raster.Begin(ui, box);
        Shade(ui, in r, CarbonSurface);
    }

    private static void CarbonSurface(float u, float v, float x, float y, float d, float gx, float gy, ref Shading s)
    {
        // A twill: bundles lying alternately at plus and minus forty-five, rounded across, each one a
        // step above the last. The height is the weave and the normal falls out of it.
        float gauge = MathF.Max(14f, 0.085f * RoomOf.Min);
        float a = (x + y) / gauge, b = (x - y) / gauge;
        int bundle = ((int)MathF.Floor(a) + (int)MathF.Floor(b) + 4096) & 1;
        float phase = bundle == 0 ? b : a;
        float round = MathF.Sin(phase * MathF.PI);
        float across = MathF.Cos(phase * MathF.PI);
        // The derivative of a bundle across its width is what makes it read as yarn and not as a
        // diamond; the sign flips with the direction the bundle lies in.
        // The rib rises across itself, so the tilt is the profile's derivative along the same axis and
        // of opposite sign: the far side of a bundle faces away from the near side.
        float across2 = MathF.Cos(phase * MathF.PI);
        float slope = across2 * 0.6f * MathF.Sign(MathF.Sin(phase * MathF.PI));
        float tilt = bundle == 0 ? slope : -slope;
        Face(ref s, tilt + gx * Lip(d), tilt + gy * Lip(d));
        s.Diffuse = RoomOf.Fibre * (0.6f + 0.4f * MathF.Abs(round));
        s.Mirror = RoomOf.FibreShine * 0.5f;
        s.F0 = 0.09f;
        s.Metal = 0.2f;                               // graphite: dark, and barely a conductor
        s.Rough = 0.3f + 0.25f * (1f - RoomOf.Gloss);
        s.Coat = 1f;                                  // and the clear coat everybody puts over it
        s.Grain = 0.35f;
    }

    private static void Iridium(Ui ui, RectF box)
    {
        Raster r = Raster.Begin(ui, box);
        Shade(ui, in r, IridiumSurface);
    }

    private static void IridiumSurface(float u, float v, float x, float y, float d, float gx, float gy, ref Shading s)
    {
        Face(ref s, gx * Lip(d), gy * Lip(d));
        // An oxide film grown on the metal. Its optical thickness follows the surface, so the colour
        // bands where the pane bends; and the path through it lengthens as the view tilts, which
        // slides the whole spectrum.
        float wave = 0.5f + 0.5f * MathF.Sin(u * 5.2f + v * 1.9f + (float)RoomOf.Time * 0.18f);
        float thickness = 260f + 620f * wave + 900f * Rim(d)
            + 120f * Noise(u * 12f, v * 12f);
        // Grazing light crosses the film at a longer angle, which is the same as the film being
        // thicker, so the bands run toward blue wherever the pane turns away.
        float tilt = 1f + 0.75f * Rim(d);

        s.Diffuse = RoomOf.Titanium * 0.25f;
        s.Mirror = Lin.Film(thickness * tilt, 0.85f + 0.4f * RoomOf.Tint);
        s.F0 = 0.55f;
        s.Metal = 0.8f;
        s.Rough = 0.16f + 0.26f * (1f - RoomOf.Gloss);
        s.Grain = 0.3f;
    }

    // ---------------------------------------------------------------------------
    // The rasterizer. A point, the surface there, and the light that answers for it.
    // ---------------------------------------------------------------------------

    /// <summary>What the frame asks for, in 0..1, plus where the lamp is in window points.</summary>
    private struct Dials
    {
        public float Gloss;
        public float Corner;
        public float Weight;
        public float Tint;
        public float Detail;
        public float LampHeight;
        public float LampX;
        public float LampY;
        public float Lit;
        public float Wallpaper;
    }

    /// <summary>What a surface function says about one point of one box.</summary>
    private struct Shading
    {
        /// <summary>The surface normal: +x right, +y down, +z out of the screen. Not yet unit length.</summary>
        public float Nx, Ny, Nz;

        public Lin Diffuse;       // what it scatters
        public Lin Mirror;        // what it reflects: white for a dielectric, the alloy for a conductor
        public Lin Absorb;        // what it keeps back on the way through
        public Lin Emit;          // what it makes
        public float F0;          // reflectance straight on
        public float Rough;       // microfacet spread
        public float Metal;       // 1 and there is no diffuse term at all
        public float Glass;       // how much of the light arrives from behind the box
        public float Depth;       // the path through it, which is what absorption is a function of
        public float Disperse;    // how far the three channels part on the way in
        public float Scatter;     // how far transmission wanders, as a fraction of the box
        public float Coat;        // a second, sharper dielectric lobe over everything
        public float Wrap;        // how far light bends past the terminator
        public float Grain;       // roughness variation, in points of texture
        public float Occlude;     // ambient occlusion
        public float Cast;        // whether the box throws a shadow at all
        public float Magnify;     // how much a pane enlarges the picture behind it
        public float EdgeGlow;    // the hairline a polished bevel catches the lamp with
        public float D;           // the signed distance to the edge, for anything measured off it
        public float Alpha;       // coverage, for light that adds rather than replaces

        public static readonly Shading Default = new()
        {
            Nz = 1f,
            Diffuse = Lin.Black,
            Mirror = Lin.White,
            Absorb = Lin.White,
            Emit = Lin.Black,
            F0 = 0.04f,
            Rough = 0.4f,
            Depth = 1f,
            Cast = 1f,
            Alpha = 1f,
            Magnify = 1f,
        };
    }

    /// <summary>A surface function: one point of one box, and what the material does there.</summary>
    private delegate void SurfaceFn(float u, float v, float x, float y, float d, float gx, float gy, ref Shading s);

    /// <summary>
    /// One box being shaded: the room it stands in, the pane inset inside it, and the cell size that
    /// resolves its corner.
    /// </summary>
    private readonly struct Raster
    {
        public readonly RectF Frame;
        public readonly RectF Pane;
        public readonly Room Room;
        public readonly float Radius;

        /// <summary>The short side of the pane: every feature that has to scale with the box does.</summary>
        public readonly float Min;

        /// <summary>The cell's side, in points.</summary>
        public readonly float Cell;

        /// <summary>The finest cell worth taking anywhere in the box, in points.</summary>
        public readonly float Fine;

        /// <summary>How far the lamp sits above the surface, in points.</summary>
        public readonly float LampHeight;

        private Raster(RectF frame, RectF pane, float radius, Room room, float cell, float fine, float lampHeight)
        {
            Frame = frame;
            Pane = pane;
            Room = room;
            Radius = radius;
            Min = MathF.Min(pane.W, pane.H);
            Cell = cell;
            Fine = fine;
            LampHeight = lampHeight;
        }

        /// <summary>
        /// Set a box up to be shaded, and publish the room it belongs to: the surface functions are
        /// static, so the room they sample is the one piece of frame state they are allowed to read.
        /// </summary>
        public static Raster Begin(Ui ui, RectF box)
        {
            Dials dials = ui.State<Dials>("dials")[0];
            float inset = MathF.Min(58f, MathF.Min(box.W, box.H) * 0.14f);
            RectF pane = new(box.X + inset, box.Y + inset, MathF.Max(4f, box.W - inset * 2f),
                MathF.Max(4f, box.H - inset * 2f));
            float min = MathF.Min(pane.W, pane.H);
            float radius = MathF.Min(30f, min * 0.32f) * (0.1f + 1.7f * dials.Corner);

            // The lamp is the pointer wherever the pointer is holding a box, and walks above the page
            // when nothing is. Per box, so a tile and the stage disagree about where light comes from
            // by exactly as much as two boxes on one desk would.
            float cx = box.X + box.W * 0.5f, cy = box.Y + box.H * 0.5f;
            float orbit = (float)(ui.Time * 0.21);
            float walk = cx + MathF.Sin(orbit) * box.W * 0.55f;
            float height = cy - box.H * (0.4f + 0.18f * MathF.Cos(orbit * 0.7f));
            bool held = dials.Lit > 0.5f
                && dials.LampX >= box.X - inset && dials.LampX <= box.X + box.W + inset
                && dials.LampY >= box.Y - inset && dials.LampY <= box.Y + box.H + inset;
            float lampX = held ? dials.LampX : walk, lampY = held ? dials.LampY : height;

            Room room = new(ui, box, pane, radius, dials, lampX, lampY);
            RoomOf = room;

            // Cells small enough to carry the corner and never so many that a frame is late. The
            // budget is per box, so a 64 point tile and a 700 point stage cost the same to shade.
            float target = MathF.Sqrt(pane.W * pane.H / (1500f + 14000f * dials.Detail * dials.Detail));
            // Two points is as fine as a cell wants to be: below that the shading costs ten times the
            // frames and the difference is invisible at any distance a person sits from a screen.
            float fine = MathF.Max(2.2f, min * 0.05f);
            float cell = Math.Clamp(target, 2.2f, MathF.Max(2.2f, min * 0.04f));
            Raster raster = new(box, pane, radius, room, cell, fine, min * (0.22f + 1.1f * dials.LampHeight));
            PlateOf = Plate.Build(raster);
            return raster;
        }

        public float CentreX => Pane.X + Pane.W * 0.5f;
        public float CentreY => Pane.Y + Pane.H * 0.5f;

        /// <summary>Where the light is across the box, -1 at the left edge to 1 at the right.</summary>
        public float Light => (Room.LampX - CentreX) / MathF.Max(1f, Pane.W * 0.5f);

        /// <summary>
        /// The signed distance to the pane's edge and the direction in which it grows, solved the way
        /// the GPU shader solves it: the same rounded rectangle, the same radii.
        /// </summary>
        public void Edge(float x, float y, out float d, out float gx, out float gy)
        {
            float hx = Pane.W * 0.5f, hy = Pane.H * 0.5f;
            float rr = MathF.Min(Radius, MathF.Min(hx, hy));
            // Inset the box by the radius before measuring, which is what turns the corner into a circle
            // and the flat sides into planes at the right distance; without it every interior point
            // saturates, and a pane's whole edge lands outside the pane.
            float qx = MathF.Abs(x - (Pane.X + hx)) - hx + rr;
            float qy = MathF.Abs(y - (Pane.Y + hy)) - hy + rr;
            float ox = MathF.Max(qx, 0f), oy = MathF.Max(qy, 0f);
            float outer = MathF.Sqrt(ox * ox + oy * oy);
            d = outer + MathF.Min(MathF.Max(ox, oy), 0f) - rr;
            if (outer > 1e-4f)
            {
                gx = (ox / outer) * (qx < 0f ? -1f : 1f);
                gy = (oy / outer) * (qy < 0f ? -1f : 1f);
            }
            else
            {
                // On the flat sides the distance grows along whichever axis is nearer the edge.
                gx = qx >= 0f ? 1f : -1f;
                gy = qy >= 0f ? 1f : -1f;
                if (MathF.Abs(qx) > MathF.Abs(qy))
                {
                    gy = 0f;
                }
                else
                {
                    gx = 0f;
                }
            }
        }
    }

    /// <summary>
    /// Walk the box and answer every point of it: the room first, then the shadow it sits in, then the
    /// material. The silhouette comes from the same signed distance the GPU reads, anti-aliased across
    /// one cell, so a shaded box has an edge and not a staircase.
    /// </summary>
    private static void Shade(Ui ui, in Raster r, SurfaceFn surface)
    {
        RectF pane = r.Pane;
        float cell = r.Cell;

        Wall(ui, in r);
        CastShadow(ui, in r, surface);

        for (float y = pane.Y - cell; y < pane.Y + pane.H + cell; y += cell)
        {
            for (float x = pane.X - cell; x < pane.X + pane.W + cell; x += cell)
            {
                r.Edge(x + cell * 0.5f, y + cell * 0.5f, out float d, out float _, out float _);
                float cover = Math.Clamp(0.5f - d / cell, 0f, 1f);
                if (cover <= 0.004f)
                {
                    continue;
                }

                // The lip is where a pane does everything it does — bends, thickens, brightens — and it
                // is a tenth of the area, so it is worth a ninth of the cell there and nowhere else.
                float sub = d > -RoomOf.Lip ? MathF.Max(r.Fine, cell / 3f) : cell;
                for (float sy = y; sy < y + cell; sy += sub)
                {
                    for (float sx = x; sx < x + cell; sx += sub)
                    {
                        float cx = sx + sub * 0.5f, cy = sy + sub * 0.5f;
                        r.Edge(cx, cy, out d, out float gx, out float gy);
                        float fine = Math.Clamp(0.5f - d / sub, 0f, 1f);
                        if (fine <= 0.004f)
                        {
                            continue;
                        }

                        Shading s = Shading.Default;
                        s.D = d;
                        surface((cx - pane.X) / pane.W, (cy - pane.Y) / pane.H, cx, cy, d, gx, gy, ref s);
                        Color ink = Radiance(in r, cx, cy, in s);
                        float a = fine * s.Alpha;
                        if (a < 0.999f)
                        {
                            // Compose the silhouette here instead of letting the renderer do it: cells
                            // overlap by a pixel to close hairline gaps, and translucent overlaps stack
                            // into a mesh. Opaque cells cannot, and the room under this point is a
                            // function call away.
                            Color under = Colour(PlateOf.At(cx, cy, false, 0f), 1f);
                            ink = new Color((byte)(under.R + (ink.R - under.R) * a),
                                (byte)(under.G + (ink.G - under.G) * a),
                                (byte)(under.B + (ink.B - under.B) * a));
                        }

                        ui.DrawRect(new RectF(sx, sy, sub + 1f, sub + 1f), ink, 0f);
                    }
                }
            }
        }
    }

    /// <summary>
    /// The room, drawn from the grid every pane samples. Its cells are the plate's own: one solve per
    /// texel for the whole box, and the wall is a copy of it, so the backdrop and the picture bent
    /// through the pane cannot drift apart.
    /// </summary>
    private static void Wall(Ui ui, in Raster r)
    {
        Plate plate = PlateOf;
        float cell = plate.Scale;
        for (float y = r.Frame.Y; y < r.Frame.Y + r.Frame.H; y += cell)
        {
            for (float x = r.Frame.X; x < r.Frame.X + r.Frame.W; x += cell)
            {
                ui.DrawRect(new RectF(x, y, cell + 1f, cell + 1f),
                    Colour(plate.At(x + cell * 0.5f, y + cell * 0.5f, false, 0f), 1f), 0f);
            }
        }
    }

    private static void CastShadow(Ui ui, in Raster r, SurfaceFn surface)
    {
        // One probe in the middle of the pane says whether this material throws a shadow at all: paper
        // that has been embossed does not, and a hologram barely does.
        Shading s = Shading.Default;
        surface(0.5f, 0.5f, r.CentreX, r.CentreY, -r.Min, 0f, 0f, ref s);
        float strength = s.Cast * (0.35f + 0.65f * RoomOf.Weight);
        if (strength <= 0.01f)
        {
            return;
        }

        // Away from the lamp, longer the lower the lamp is, and soft in proportion to how far the
        // source is: the renderer's Gaussian is a real falloff, so one pass is a penumbra and one is
        // the contact shadow, and the two together are why the box is on something.
        float reach = 0.12f + 0.5f * (1f - RoomOf.LampHeight);
        float dx = (r.CentreX - RoomOf.LampX) * reach;
        float dy = MathF.Abs(r.CentreY - RoomOf.LampY) * reach * 0.25f + r.Min * 0.05f;
        ui.DrawShadow(r.Pane, Color.Rgb(0x000000).WithAlpha(0.26f * strength), MathF.Min(34f, r.Min * 0.24f),
            -1f, dx, dy, r.Radius);
        ui.DrawShadow(r.Pane, Color.Rgb(0x000000).WithAlpha(0.34f * strength), 3f, -1f, dx * 0.1f, 2f, r.Radius);
    }

    /// <summary>
    /// The one lighting equation. Everything above is geometry and reflectance; this is what a point of
    /// a surface does with them.
    /// </summary>
    private static Color Radiance(in Raster r, float x, float y, in Shading s)
    {
        Room room = r.Room;
        float nl = MathF.Sqrt(s.Nx * s.Nx + s.Ny * s.Ny + s.Nz * s.Nz);
        float inv = nl > 1e-5f ? 1f / nl : 1f;
        float nx = s.Nx * inv, ny = s.Ny * inv, nz = Math.Clamp(s.Nz * inv, 0.05f, 1f);

        float lx = room.LampX - x, ly = room.LampY - y, lz = r.LampHeight;
        float ll = MathF.Sqrt(lx * lx + ly * ly + lz * lz);
        float lni = 1f / MathF.Max(1f, ll);
        lx *= lni;
        ly *= lni;
        lz *= lni;

        // A lamp is not a directional light: it falls off, and the falloff is what makes a tile and a
        // stage disagree about their highlights in real life, and what should make them do it here.
        float falloff = 1f / (1f + (ll * ll) / (room.Reach * room.Reach));
        float ndl = MathF.Max(0f, nx * lx + ny * ly + nz * lz);

        // The half vector, the eye being straight out of the screen.
        float hx = lx, hy = ly, hz = lz + 1f;
        float hl = MathF.Sqrt(hx * hx + hy * hy + hz * hz);
        float hni = 1f / MathF.Max(1e-4f, hl);
        hx *= hni;
        hy *= hni;
        hz *= hni;
        float ndh = MathF.Max(0f, nx * hx + ny * hy + nz * hz);
        float ldh = MathF.Max(0f, lx * hx + ly * hy + lz * hz);

        float rough = Math.Clamp(s.Rough + 0.22f * s.Grain * (Noise(x * 0.6f, y * 0.6f) - 0.5f), 0.01f, 1f);
        float a = rough * rough;
        float a2 = a * a;
        float dn = ndh * ndh * (a2 - 1f) + 1f;
        float distribution = a2 / (MathF.PI * dn * dn);
        float k = 0.5f * a;
        float visibility = (nz / (nz * (1f - k) + k)) * (ndl / (ndl * (1f - k) + k));
        float one = 1f - ldh, one2 = one * one;
        float fresnel = s.F0 + (1f - s.F0) * one2 * one2 * one;

        // Diffuse, wrapped: a rough face scatters some of what it receives sideways, so the terminator
        // is a shoulder rather than a cliff.
        float lambert = Math.Clamp((ndl + s.Wrap) / (1f + s.Wrap), 0f, 1f) * (1f - s.Metal);

        // Hemispherical ambient: sky above, floor below, and a normal tilted either way sees more of
        // one than of the other. This is what keeps a shaded box from reading as a black silhouette.
        Lin ambient = Lin.Lerp(room.GroundLight, room.SkyLight, 0.5f + 0.5f * -ny) * (1f - 0.75f * s.Occlude);
        Lin result = s.Diffuse * (room.Key * (lambert * falloff * 2.6f) + ambient);

        // Transmission: the room, bent. A slab with parallel faces gives the ray back parallel but
        // displaced by the thickness it went through at an angle — which is why a pane shifts the
        // picture hardest where its edge turns, and hardly at all across the middle.
        float frost = Math.Clamp(s.Scatter * room.Min / MathF.Max(1f, room.Min * 0.012f), 0f, 1f);
        if (s.Glass > 0.001f)
        {
            float shift = s.Depth * room.Min * 0.011f;
            float ox = nx * shift, oy = ny * shift;
            float zx = r.CentreX + (x - r.CentreX) / s.Magnify;
            float zy = r.CentreY + (y - r.CentreY) / s.Magnify;
            Lin through = s.Disperse > 0.01f
                ? Refracted(room, zx, zy, s, ox, oy, frost)
                : PlateOf.At(zx + ox, zy + oy, false, frost);
            // Beer-Lambert: what survives is a power of what would survive one unit of path.
            float path = s.Depth;
            Lin pass = new(MathF.Pow(Math.Clamp(s.Absorb.R, 0f, 1f), path),
                MathF.Pow(Math.Clamp(s.Absorb.G, 0f, 1f), path),
                MathF.Pow(Math.Clamp(s.Absorb.B, 0f, 1f), path));
            result = Lin.Lerp(result, through * pass, s.Glass);
        }

        // The room mirrored, at the rate the surface is willing to give it back.
        float grazing = 1f - nz, g2 = grazing * grazing;
        float reflect = (s.F0 + (1f - s.F0) * g2 * g2 * grazing) * (1f - rough * 0.55f);
        float mshift = room.Min * 0.12f;
        result = result + PlateOf.At(x - nx * mshift, y - ny * mshift, true, frost * 0.5f)
            * (s.Mirror * (reflect * (0.5f + 0.5f * room.Gloss)));

        // The lamp's own image. A conductor takes it in the colour of the alloy; a dielectric in white.
        float specular = distribution * visibility * fresnel * falloff;
        result = result + s.Mirror * (specular * (s.Metal > 0.5f ? 0.42f : 0.16f));

        if (s.Coat > 0.001f)
        {
            // The varnish: a dielectric lobe of its own, fixed and sharp, over whatever is beneath it.
            float cdn = ndh * ndh * -0.997f + 1f;
            result = result + Lin.White * (0.0025f / (cdn * cdn) * 0.06f * falloff * s.Coat);
        }

        // The polished bevel catches the lamp along the whole silhouette: the brightest line on any
        // pane, and the only part of its edge that is not the background showing through.
        if (s.EdgeGlow > 0.001f)
        {
            float hairline = Math.Clamp(1f - MathF.Abs(s.D) / MathF.Max(6f, room.Min * 0.034f), 0f, 1f);
            result = result + (room.Key * 0.3f + Lin.White * 0.06f)
                * (hairline * hairline * (3f - 2f * hairline) * s.EdgeGlow);
        }

        return Colour(result + s.Emit, 1f);
    }

    /// <summary>
    /// The room along three slightly different paths, one per channel: dispersion. Three fetches from
    /// the grid, because the world behind the pane has already been solved once for everyone.
    /// </summary>
    private static Lin Refracted(Room room, float x, float y, in Shading s, float ox, float oy, float frost)
    {
        float split = s.Disperse * 0.003f * room.Min * s.Depth;
        Lin red = PlateOf.At(x + ox + split, y + oy + split * 0.6f, false, frost);
        Lin green = PlateOf.At(x + ox, y + oy, false, frost);
        Lin blue = PlateOf.At(x + ox - split, y + oy - split * 0.6f, false, frost);
        return new Lin(red.R, green.G, blue.B);
    }

    /// <summary>Linear light to the eight bits the API takes, on a shoulder rather than a clip.</summary>
    private static Color Colour(Lin value, float alpha)
    {
        // A specular that clips is a flat white disc; one that rolls off is a light. The curve and the
        // sRGB encode are one lookup, because this runs once per channel per cell per frame.
        float r = value.R / (1f + value.R), g = value.G / (1f + value.G), b = value.B / (1f + value.B);
        return new Color(EncodeTab[Math.Clamp((int)(r * 1023f), 0, 1023)],
            EncodeTab[Math.Clamp((int)(g * 1023f), 0, 1023)],
            EncodeTab[Math.Clamp((int)(b * 1023f), 0, 1023)],
            (byte)(Math.Clamp(alpha, 0f, 1f) * 255f + 0.5f));
    }

    private static readonly byte[] EncodeTab = BuildEncodeTab();

    private static byte[] BuildEncodeTab()
    {
        byte[] tab = new byte[1024];
        for (int i = 0; i < tab.Length; i++)
        {
            float v = i / 1023f;
            tab[i] = (byte)(Math.Clamp(1.055f * MathF.Pow(v, 1f / 2.4f) - 0.055323f, 0f, 1f) * 255f + 0.5f);
        }

        return tab;
    }

    // ---- the room, as a buffer ------------------------------------------------

    /// <summary>
    /// The room solved once into a grid, plus the same grid blurred. Every transmission, reflection and
    /// embossed albedo reads this instead of re-solving the room: a pane that samples nine points of the
    /// world used to evaluate the world nine times, and now it interpolates twice.
    /// </summary>
    private readonly struct Plate
    {
        public readonly RectF Frame;
        public readonly int W, H;
        public readonly float Scale;
        public readonly float[] Clear, Frosted;

        private Plate(RectF frame, int w, int h, float scale, float[] clear, float[] frosted)
        {
            Frame = frame;
            W = w;
            H = h;
            Scale = scale;
            Clear = clear;
            Frosted = frosted;
        }

        /// <summary>
        /// Fill a plate: the room at each texel's centre, then two passes of a three-tap box in each
        /// direction, which is the smooth wide falloff a diffusing sheet is supposed to produce.
        /// </summary>
        public static Plate Build(in Raster r)
        {
            float scale = MathF.Max(2.5f, r.Min * 0.012f);
            int w = Math.Max(1, (int)MathF.Ceiling(r.Frame.W / scale));
            int h = Math.Max(1, (int)MathF.Ceiling(r.Frame.H / scale));
            float[] clear = Rent(ref _scratch, w * h * 3);
            float[] frosted = Rent(ref _scratch2, w * h * 3);
            float[] temp = Rent(ref _scratch3, w * h * 3);
            Room room = r.Room;

            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    Lin col = room.Seen(r.Frame.X + (x + 0.5f) * scale, r.Frame.Y + (y + 0.5f) * scale, false);
                    int at = (y * w + x) * 3;
                    clear[at] = col.R;
                    clear[at + 1] = col.G;
                    clear[at + 2] = col.B;
                }
            }

            System.Array.Copy(clear, frosted, w * h * 3);
            for (int pass = 0; pass < 2; pass++)
            {
                Smooth(frosted, temp, w, h, true);
                Smooth(frosted, temp, w, h, false);
            }

            return new Plate(r.Frame, w, h, scale, clear, frosted);
        }

        private static void Smooth(float[] source, float[] work, int w, int h, bool horizontal)
        {
            int lines = horizontal ? h : w;
            int run = horizontal ? w : h;
            for (int line = 0; line < lines; line++)
            {
                for (int channel = 0; channel < 3; channel++)
                {
                    for (int i = 0; i < run; i++)
                    {
                        int here = Index(line, i, w, horizontal) * 3 + channel;
                        int prev = Index(line, Math.Max(0, i - 1), w, horizontal) * 3 + channel;
                        int next = Index(line, Math.Min(run - 1, i + 1), w, horizontal) * 3 + channel;
                        work[here] = (source[prev] + 2f * source[here] + source[next]) / 4f;
                    }
                }
            }

            System.Array.Copy(work, source, w * h * 3);
        }

        private static int Index(int line, int i, int w, bool horizontal) => horizontal ? line * w + i : i * w + line;

        /// <summary>
        /// The room at a point, bilinear, mirrored on demand, and mixed between the clear solve and the
        /// blurred one. This is what makes the cost of frost, dispersion and reflection three fetches
        /// instead of a hundred, and why they can be paid for at every point of every box.
        /// </summary>
        public Lin At(float x, float y, bool mirror, float frost)
        {
            if (mirror)
            {
                x = Frame.X + Frame.X + Frame.W - x;
            }

            float fx = Math.Clamp((x - Frame.X) / Scale - 0.5f, 0f, W - 1f);
            float fy = Math.Clamp((y - Frame.Y) / Scale - 0.5f, 0f, H - 1f);
            int ix = (int)fx, iy = (int)fy;
            float tx = fx - ix, ty = fy - iy;
            int jx = Math.Min(ix + 1, W - 1), jy = Math.Min(iy + 1, H - 1);
            float w00 = (1f - tx) * (1f - ty), w10 = tx * (1f - ty), w01 = (1f - tx) * ty, w11 = tx * ty;
            return new Lin(Tap(Clear, Frosted, frost, ix, iy, jx, jy, W, w00, w10, w01, w11, 0),
                Tap(Clear, Frosted, frost, ix, iy, jx, jy, W, w00, w10, w01, w11, 1),
                Tap(Clear, Frosted, frost, ix, iy, jx, jy, W, w00, w10, w01, w11, 2));
        }

        private static float Tap(float[] clear, float[] frosted, float frost, int ix, int iy, int jx, int jy,
            int w, float w00, float w10, float w01, float w11, int channel)
        {
            float sharp = clear[(iy * w + ix) * 3 + channel] * w00 + clear[(jy * w + ix) * 3 + channel] * w10
                + clear[(iy * w + jx) * 3 + channel] * w01 + clear[(jy * w + jx) * 3 + channel] * w11;
            if (frost <= 0.001f)
            {
                return sharp;
            }

            float soft = frosted[(iy * w + ix) * 3 + channel] * w00 + frosted[(jy * w + ix) * 3 + channel] * w10
                + frosted[(iy * w + jx) * 3 + channel] * w01 + frosted[(jy * w + jx) * 3 + channel] * w11;
            return sharp + (soft - sharp) * frost;
        }
    }

    // Three grids, rented once and reused by every box in the frame: a plate is only read while the box
    // that built it is being shaded, and nothing survives the frame anyway.
    [ThreadStatic]
    private static float[] _scratch = [], _scratch2 = [], _scratch3 = [];

    private static float[] Rent(ref float[] buffer, int size)
    {
        // Thread-static, so the first frame on a thread finds nothing to grow.
        buffer ??= new float[size];
        if (buffer.Length < size)
        {
            buffer = new float[size];
        }

        return buffer;
    }

    // ---- the room -------------------------------------------------------------

    /// <summary>
    /// The room every box stands in: a function of a point rather than a bitmap, which is what lets a
    /// material sample the world it is standing in and still agree with the backdrop it lies on. The
    /// visible wall and the refracted one are the same expression, evaluated twice.
    /// </summary>
    private readonly struct Room
    {
        public readonly RectF Frame;
        public readonly double Time;
        public readonly float LampX, LampY, LampHeight;
        public readonly float Gloss, Tint, Weight, Wallpaper;

        /// <summary>The pane's short side: what a feature that scales with the box is scaled by.</summary>
        public readonly float Min;

        /// <summary>How far the rounded edge reaches inward, which is where a pane stops being flat.</summary>
        public readonly float Lip;

        /// <summary>How far the lamp reaches: past this, the light is decoration.</summary>
        public readonly float Reach;

        // Linear, because light adds in ones and not in two-hundred-and-fifties.
        public readonly Lin Sky, Ground, Key, SkyLight, GroundLight, Grid;
        public readonly Lin Steel, Plastic, Paper, Titanium, Glass, Dye, Gas, Fibre, FibreShine, Carbons;
        public readonly Lin Sphere1, Sphere2;

        public Room(Ui ui, RectF frame, RectF pane, float radius, Dials d, float lampX, float lampY)
        {
            Frame = frame;
            Time = ui.Time;
            LampX = lampX;
            LampY = lampY;
            LampHeight = d.LampHeight;
            Gloss = d.Gloss;
            Tint = d.Tint;
            Weight = d.Weight;
            Wallpaper = d.Wallpaper;
            Min = MathF.Min(pane.W, pane.H);
            Lip = MathF.Max(2f, MathF.Min(0.16f * Min, radius));
            Reach = Min * (1.2f + 3f * d.LampHeight);

            Color accent = ui.TokenColor(Token.Accent);
            Sky = Lin.From(Color.Mix(ui.TokenColor(Token.AccentSubtle), ui.TokenColor(Token.Surface), 0.25f));
            Ground = Lin.From(Color.Mix(ui.TokenColor(Token.Background), Color.Rgb(0x000000), 0.55f));
            Key = Lin.From(Color.Rgb(0xFFF2DE)) * (1.6f + 1.6f * d.Weight);
            // The ambient is what a surface would look like with nothing but the room on it, and a
            // token names a look rather than a reflectance, so it has to be able to reproduce one.
            SkyLight = Sky * 1.4f + Key * 0.04f;
            GroundLight = Ground * 1.1f;
            Grid = Lin.From(Color.Mix(ui.TokenColor(Token.Border), ui.TokenColor(Token.Surface), 0.4f));
            Steel = Lin.From(Color.Mix(ui.TokenColor(Token.SurfaceRaised), Color.Rgb(0xCBD2DA), 0.45f));
            Plastic = Lin.From(Color.Mix(ui.TokenColor(Token.SurfaceRaised), accent, 0.06f));
            Paper = Lin.From(ui.TokenColor(Token.Surface));
            Titanium = Lin.From(Color.Mix(ui.TokenColor(Token.SurfaceMuted), Color.Rgb(0xC0B8C8), 0.45f));
            Glass = Lin.From(Color.Mix(Color.Rgb(0xD8F0E8), Color.Rgb(0xFFFFFF), 0.62f - 0.5f * d.Tint));
            Dye = Lin.From(Color.Mix(accent, Color.Rgb(0xFFFFFF), 0.55f - 0.5f * d.Tint));
            Gas = Lin.From(Color.Mix(accent, Color.Rgb(0xFFFFFF), 0.22f)) * 1.3f;
            Fibre = Lin.From(Color.Mix(ui.TokenColor(Token.Background), Color.Rgb(0x000000), 0.4f));
            FibreShine = Lin.From(Color.Mix(ui.TokenColor(Token.SurfaceMuted), Color.Rgb(0xFFFFFF), 0.3f));
            Carbons = Lin.From(Color.Mix(ui.TokenColor(Token.Background), Color.Rgb(0x000000), 0.72f));
            Sphere1 = Lin.From(Color.Series(0));
            Sphere2 = Lin.From(Color.Series(3));
        }

        /// <summary>
        /// What the room looks like at one point. Mirrored, it is what a glossy face gives back, since
        /// a vertical pane reflects the other side of the room it is in.
        /// </summary>
        public Lin Seen(float x, float y, bool mirror)
        {
            if (Wallpaper < 0.5f)
            {
                return Paper * 0.7f;
            }

            float w = MathF.Max(1f, Frame.W), h = MathF.Max(1f, Frame.H);
            float u = (x - Frame.X) / w, v = (y - Frame.Y) / h;
            if (mirror)
            {
                u = 1f - u;
            }

            // Sky over floor. The seam between them is the horizon every reflection needs, and the
            // reason a polished box never looks like a flat grey sticker.
            const float Horizon = 0.6f;
            float t = Math.Clamp((v - (Horizon - 0.22f)) / 0.44f, 0f, 1f);
            Lin col = Lin.Lerp(Sky * (0.55f + 0.45f * (1f - v)), (Ground + Sky * 0.35f) * (0.55f + 0.7f * v), t * t);

            // The lamp in the sky it belongs to: a core, and the glare around it.
            float lx = (x - LampX) / w, ly = (y - LampY) / h;
            float glare = 1f / (1f + (lx * lx + ly * ly) * 300f);
            col = col + Key * (glare * glare * 0.5f + glare * 0.35f);

            // A floor that recedes, because a flat pattern reads as a picture and a receding one as a
            // place — and it is a place that a refracting pane has to bend.
            if (v > Horizon)
            {
                float depth = (v - Horizon) / (1f - Horizon);
                float row = MathF.Floor(depth * depth * 13f);
                float lane = MathF.Floor((u - 0.5f) / (0.06f + 0.12f * depth) + (row % 2f) * 0.5f + 48f);
                float checker = (lane + row) % 2f;
                col = Lin.Lerp(col, col + Grid * 0.9f, checker * 0.55f * (1f - depth * 0.5f));
            }

            col = Ball(col, x, y, 0.24f, 0.44f, 0.15f, Sphere1, mirror);
            col = Ball(col, x, y, 0.78f, 0.52f, 0.09f, Sphere2, mirror);
            return col;
        }

        /// <summary>
        /// A sphere is the smallest thing that proves a lamp exists: a terminator, a lit limb, an edge
        /// that picks the room back up, and a shadow stretched away from the light that made it.
        /// </summary>
        private Lin Ball(Lin over, float x, float y, float fu, float fv, float fr, Lin dye, bool mirror)
        {
            if (mirror)
            {
                fu = 1f - fu;
            }

            // Measured in points, because a ball that is round in each normalized axis is an ellipse as
            // soon as the room is not square — and everything bent through a pane inherits it.
            float rad = MathF.Max(1f, fr * Frame.H);
            float cx = Frame.X + fu * Frame.W, cy = Frame.Y + fv * Frame.H;
            float dx = (x - cx) / rad, dy = (y - cy) / rad;
            float d2 = dx * dx + dy * dy;
            if (d2 >= 1f)
            {
                // Grounded, and only where the floor is: the shadow is the ball's footprint squashed
                // onto the ground and slid away from the lamp.
                if (y < cy + rad * 0.55f)
                {
                    return over;
                }

                float sx = (x - (cx + (cx - LampX) * 0.1f)) / (rad * 1.15f);
                float sy = (y - (cy + rad * 0.85f)) / (rad * 0.3f);
                float sd = sx * sx + sy * sy;
                return sd < 1.7f ? over * (1f - 0.5f * Math.Clamp(1f - sd / 1.7f, 0f, 1f)) : over;
            }

            float nz = MathF.Sqrt(1f - d2);
            float lx = (LampX - x) / rad, ly = (LampY - y) / rad;
            float ll = MathF.Sqrt(lx * lx + ly * ly + 0.3f);
            float lambert = Math.Clamp((-dx * lx - dy * ly + nz * 0.55f) / (ll * 1.2f) + 0.18f, 0f, 1.5f);
            // The limb picks the room back up, and the lobe is the lamp's own image on the ball.
            float grazing = 1f - nz;
            float g2 = grazing * grazing;
            float lobe = g2 * g2 * g2 * grazing * 5f;
            return dye * lambert * 0.9f + over * 0.1f + Sky * (0.1f + 0.4f * g2 * g2) + Key * lobe * 0.6f;
        }
    }

    /// <summary>
    /// The room for the box being shaded right now. <see cref="Raster.Begin"/> writes it; the surface
    /// functions read it. It is the only frame state a shader sees, and it is written before anything
    /// is walked, so no two points of one box can disagree about where the light is.
    /// </summary>
    [ThreadStatic]
    private static Room RoomOf;

    /// <summary>The plate for the box being shaded, for the few surfaces that sample the room directly.</summary>
    [ThreadStatic]
    private static Plate PlateOf;

    /// <summary>The room at a point, from the grid rather than from the function.</summary>
    private static Lin Sample(float x, float y, float frost) => PlateOf.At(x, y, false, frost);

    // ---- the shading helpers every material shares ----------------------------

    private static void Face(ref Shading s, float tx, float ty)
    {
        s.Nx = tx;
        s.Ny = ty;
        s.Nz = 1f;
    }

    /// <summary>
    /// How far a pane's surface tilts at this point: nothing over the face, and everything inside the
    /// lip, where the edge turns up. It is the corner radius read as a height field — a magnitude only,
    /// because the direction comes from the edge, whose own gradient is constant across each quadrant.
    /// A dome points somewhere else, so it is tilted separately.
    /// </summary>
    private static float Lip(float d)
    {
        float t = Math.Clamp(1f + d / RoomOf.Lip, 0f, 1f);
        return t * t * t * 2.4f;
    }

    /// <summary>
    /// Tilt a point away from the middle of the box, for anything moulded rather than ground: a crown,
    /// a dish, the dome of a pressed panel.
    /// </summary>
    private static void Radial(float u, float v, float strength, ref Shading s)
    {
        s.Nx += (u * 2f - 1f) * strength;
        s.Ny += (v * 2f - 1f) * strength;
    }

    /// <summary>
    /// How near the edge this is: 0 once a lip's width inside the pane, 1 at the silhouette. The point
    /// is inside, so the distance is negative, and the profile is the same one <see cref="Lip"/> reads.
    /// </summary>
    private static float Rim(float d) => Math.Clamp(1f + d / RoomOf.Lip, 0f, 1f);

    /// <summary>How near a corner, for the ambient occlusion a moulding gathers in its own angles.</summary>
    private static float Corner(float u, float v)
    {
        float dx = u * 2f - 1f, dy = v * 2f - 1f;
        return Math.Clamp((dx * dx + dy * dy - 0.9f) * 1.6f, 0f, 1f);
    }

    /// <summary>
    /// A soft light that has to fall outside the shading loop, because it is not on the box: the
    /// renderer's Gaussian, which over a flat rounded rect is a falloff rather than a shape.
    /// </summary>
    private static void Glow(Ui ui, float cx, float cy, float w, float h, Color ink, float blur)
    {
        ui.DrawShadow(new RectF(cx - w * 0.5f, cy - h * 0.5f, MathF.Max(1f, w), MathF.Max(1f, h)),
            ink, MathF.Max(1f, blur), 0f, 0f, 0f, h * 0.5f);
    }

    /// <summary>
    /// The light a slab gathers and throws on the far side: opposite the lamp, widened by the bend, and
    /// coloured by whatever the material kept on the way through. Real caustics are brighter than the
    /// light that made them, which is the part a shadow can never get.
    /// </summary>
    private static void Caustic(Ui ui, in Raster r, Lin dye, float strength)
    {
        float reach = 0.14f + 0.55f * (1f - r.Room.LampHeight);
        float cx = r.CentreX + (r.CentreX - r.Room.LampX) * reach;
        float cy = r.Pane.Y + r.Pane.H + r.Min * 0.1f;
        Color ink = dye.Swatch;
        Glow(ui, cx, cy, r.Pane.W * 0.85f, r.Min * 0.1f, ink.WithAlpha(0.16f * strength), r.Min * 0.14f);
        Glow(ui, cx, cy, r.Pane.W * 0.35f, r.Min * 0.04f, ink.WithAlpha(0.2f * strength), r.Min * 0.05f);
    }

    // ---- small maths ----------------------------------------------------------

    private static float Noise(float x, float y)
    {
        int xi = (int)MathF.Floor(x), yi = (int)MathF.Floor(y);
        float xf = x - xi, yf = y - yi;
        float u = xf * xf * (3f - 2f * xf), v = yf * yf * (3f - 2f * yf);
        float a = Hash(xi, yi), b = Hash(xi + 1, yi), c = Hash(xi, yi + 1), e = Hash(xi + 1, yi + 1);
        return a + (b - a) * u + (c - a) * v + (a - b - c + e) * u * v;
    }

    private static float Hash(int x, int y)
    {
        unchecked
        {
            int h = x * 374761393 + y * 668265263;
            h = (h ^ (h >> 13)) * 1274126177;
            h ^= h >> 16;
            return (h & 0xFFFF) / 65535f;
        }
    }

    /// <summary>A linear colour: shading happens in these, and only at the end in the API's bytes.</summary>
    private readonly struct Lin
    {
        public readonly float R, G, B;

        public Lin(float r, float g, float b) { R = r; G = g; B = b; }

        public static readonly Lin White = new(1f, 1f, 1f);
        public static readonly Lin Black = new(0f, 0f, 0f);

        /// <summary>The colour as a swatch, for the few things still drawn as shapes.</summary>
        public Color Swatch => new(ToByte(R), ToByte(G), ToByte(B));

        public static Lin From(Color c) => new(ToLinear(c.R), ToLinear(c.G), ToLinear(c.B));

        public static Lin Lerp(Lin a, Lin b, float t) => new(a.R + (b.R - a.R) * t, a.G + (b.G - a.G) * t,
            a.B + (b.B - a.B) * t);

        public static Lin operator *(Lin a, float k) => new(a.R * k, a.G * k, a.B * k);

        /// <summary>Channel-wise: absorption takes one channel at a time, and so does a dye.</summary>
        public static Lin operator *(Lin a, Lin b) => new(a.R * b.R, a.G * b.G, a.B * b.B);

        public static Lin operator +(Lin a, Lin b) => new(a.R + b.R, a.G + b.G, a.B + b.B);

        private static float ToLinear(byte v) => MathF.Pow(v / 255f, 2.2f);

        private static byte ToByte(float v) => (byte)(Math.Clamp(v, 0f, 1f) * 255f + 0.5f);

        /// <summary>
        /// The colour of a dielectric film of <paramref name="thickness"/> nanometres: how much of each
        /// wavelength is left standing after the round trip between its two faces.
        /// </summary>
        public static Lin Film(float thickness, float strength)
        {
            return new Lin(Reflect(thickness, 650f, strength), Reflect(thickness, 550f, strength),
                Reflect(thickness, 450f, strength));
        }

        private static float Reflect(float thickness, float wavelength, float strength)
        {
            // Two beams, half a wavelength of phase on reflection off the denser side, and the
            // interference term the colour of anodised metal actually is.
            float contrast = Math.Clamp(strength, 0f, 1f);
            return 0.04f + 0.5f * contrast * (1f - MathF.Cos(4f * MathF.PI * thickness / wavelength));
        }
    }
}
