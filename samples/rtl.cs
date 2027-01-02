#:project ../src/CuiSharp/CuiSharp.csproj
// #:package CuiSharp@1.6.1
#:property PublishAot=true
#:property OptimizationPreference=Size
#:property InvariantGlobalization=true
#:property StripSymbols=true
#:property OutputType=WinExe
#:property ApplicationIcon=rtl.ico

using CuiSharp;

// ---------------------------------------------------------------------------
// RTL / فارسی — a Persian, right-to-left reference app for CuiSharp.
//
//   run     dotnet run rtl.cs
//   ship    dotnet publish rtl.cs -c Release -o .
//   drive   dotnet cui tree|png|session -p rtl.cs
//
// STRUCTURE (top to bottom)
//   Entry          RtlDemo.Run -> CuiApp.Run
//   RtlDemo        window shell: header, tabs, pages, footer, dialog
//   Overview       metrics, recent activity, project progress, quick actions
//   Forms          RTL text fields, select, date picker, switches, radios, slider, chips
//   Orders         searchable table with badges, selection and mirrored columns
//   Direction      Persian shaping, ZWNJ, mixed bidi, nested LTR and Auto rows
//   Dialog         invite dialog opened from the quick actions
//   PersianText    Localization for months, weekdays and Today
//   DemoData       static Persian rows, labels and column definitions
//
// CRITICAL
//   - The whole app sets `CuiAppOptions.Direction = Direction.Rtl`; every container inherits it.
//   - Persian needs a covering face: set `CUISHARP_RTL_FONT` to a TTF/OTF path, or let the sample
//     find the system face once. The bundled CuiSharp faces are Latin-only.
//   - Ui and every scope are ref structs: `using`, never capture across frames.
//   - Steady-state frames allocate 0 B: labels and rows are static, state lives on RtlDemo.
// ---------------------------------------------------------------------------

return RtlDemo.Run();

internal sealed class RtlDemo : IDisposable
{
    private const string AppTitle = "پنل نمونهٔ راست‌به‌چپ";
    private const string PersianSample = "سلام دنیا";

    private readonly Localization _localization;
    private readonly bool[] _interests = [true, false, true, false, true, false, true];
    private bool _started;
    private int _page;
    private string _fullName = "سارا محمدی";
    private string _email = "sara@example.com";
    private string _phone = "۰۹۱۲ ۳۴۵ ۶۷۸۹";
    private int _city;
    private Date _birth = new(1994, 5, 12);
    private bool _notify = true;
    private bool _twoFactor;
    private bool _newsletter;
    private int _contact;
    private float _satisfaction = 78f;
    private string _search = "";
    private int _statusFilter;
    private int _selectedOrder = -1;
    private bool _inviteOpen;
    private string _inviteEmail = "";
    private string _inviteNote = "";

    public RtlDemo()
    {
        _localization = PersianText.Create();
    }

    public CuiAppOptions Options => new()
    {
        Title = AppTitle,
        Width = 1180,
        Height = 920,
        MinWidth = 760,
        MinHeight = 600,
        Theme = Theme.Light,
        Accent = Accent.Blue,
        Direction = Direction.Rtl,
    };

    public static int Run()
    {
        using RtlDemo app = new();
        return CuiApp.Run(app.Options, app.Draw);
    }

    public void Draw(Ui ui)
    {
        if (!_started)
        {
            _started = true;
            LoadPersianFont(ui);
            ui.SetLocalization(_localization);
        }

        using (ui.Column(new Box { Width = Size.Fill, Height = Size.Fill }))
        {
            DrawHeader(ui);
            ui.Separator();

            using (ui.Box(new Box { Width = Size.Fill, PadX = 24, PadTop = 12, PadBottom = 4 }))
            {
                ui.Tabs("rtl-tabs", DemoData.TabNames, ref _page, new TabsOpts
                {
                    Icons = DemoData.TabIcons,
                    Variant = TabsVariant.Pill,
                });
            }

            using (ui.Scroll(new ScrollOpts { Id = "rtl-scroll", Width = Size.Fill, FadeEdges = true }))
            using (ui.Column(new Box { Width = Size.Fill, PadX = 24, PadY = 18, Gap = 16 }))
            {
                switch (_page)
                {
                    case 1:
                        DrawForms(ui);
                        break;
                    case 2:
                        DrawOrders(ui);
                        break;
                    case 3:
                        DrawDirection(ui);
                        break;
                    default:
                        DrawOverview(ui);
                        break;
                }
            }

            ui.Separator();
            DrawFooter(ui);
            DrawInviteDialog(ui);
        }
    }

    public void Dispose()
    {
        _localization.Dispose();
    }

    // ---- 1. Window shell ---------------------------------------------------

    private static void LoadPersianFont(Ui ui)
    {
        string? path = Environment.GetEnvironmentVariable("CUISHARP_RTL_FONT");
        if (!string.IsNullOrEmpty(path))
        {
            Font face = ui.LoadFont(path);
            if ((int)face >= 0)
            {
                ui.SetFont(Font.Body, face);
                ui.SetFont(Font.Medium, face);
                ui.SetFont(Font.Display, face);
                return;
            }
        }

        // Synchronous single-sample probe so the first frame already paints Persian.
        ui.UseSystemFontFallback(PersianSample);
    }

    private static void DrawHeader(Ui ui)
    {
        using (ui.Row(new Box
        {
            Width = Size.Fill,
            PadX = 24,
            PadTop = 18,
            PadBottom = 14,
            Gap = 14,
            Align = Align.Center,
            Wrap = true,
        }))
        {
            ui.Avatar("سارا محمدی", new AvatarOpts { Size = 46, Status = "online" });

            using (ui.Column(new Box { Width = Size.Fill, MinWidth = 240, Gap = 1 }))
            {
                ui.Heading(AppTitle, 1);
                ui.Secondary("چیدمان آینه‌ای، متن فارسی UTF-8 و ترتیب دوجهته در CuiSharp");
            }

            ui.Badge("UTF-8", new BadgeOpts { Tone = Tone.Info, Icon = Icons.Globe });
            if (ui.Button("پوسته", new ButtonOpts
            {
                Icon = Icons.Moon,
                Variant = ButtonVariant.Outline,
                Tooltip = "تغییر پوستهٔ روشن و تیره",
            }))
            {
                ui.ToggleTheme();
            }
        }
    }

    private static void DrawFooter(Ui ui)
    {
        using (ui.Row(new Box
        {
            Width = Size.Fill,
            PadX = 24,
            PadY = 10,
            Gap = 10,
            Align = Align.Center,
            Wrap = true,
        }))
        {
            ui.Secondary("CuiSharp 1.6.1 — نمونهٔ مرجع راست‌به‌چپ");
            ui.Spacer();
            ui.Badge("فارسی", new BadgeOpts { Tone = Tone.Teal, Dot = true });
            ui.Badge("Direction.Rtl", new BadgeOpts { Tone = Tone.Info });
        }
    }

    // ---- 2. Pages ----------------------------------------------------------

    private void DrawOverview(Ui ui)
    {
        ui.Alert("این برنامه با جهت راست‌به‌چپ اجرا می‌شود", new AlertOpts
        {
            Description = "چیدمان، کلیک‌ها، نوارها و جدول‌ها آینه شده‌اند. متن فارسی با شکل‌دهی و ترتیب دوجهته ترسیم می‌شود.",
            Tone = Tone.Info,
            Icon = Icons.Info,
        });

        using (ui.Box(new Box { Dir = Dir.Grid, Columns = 3, MinColumnWidth = 200, Gap = 16 }))
        {
            ui.Metric("کاربران فعال", "۲,۴۸۰", new MetricOpts
            {
                Icon = Icons.Users,
                Delta = 12.4f,
                DeltaLabel = "۱۲٫۴٪ رشد ماهانه",
            });
            ui.Metric("سفارش‌های امروز", "۳۴۵", new MetricOpts
            {
                Icon = Icons.ShoppingCart,
                Delta = 8.1f,
                DeltaLabel = "۸٫۱٪ نسبت به دیروز",
            });
            ui.Metric("میانگین رضایت", "۹۴٪", new MetricOpts
            {
                Icon = Icons.Smile,
                Delta = 2.5f,
                DeltaLabel = "۲٫۵٪ بهبود",
            });
        }

        using (ui.Box(new Box { Dir = Dir.Grid, Columns = 2, MinColumnWidth = 340, Gap = 16 }))
        {
            DrawActivityCard(ui);
            DrawProgressCard(ui);
        }

        using (ui.Card(new Card { Gap = 12 }))
        {
            ui.Heading("اقدام‌های سریع", 4);
            ui.Secondary("دکمه‌ها و دیالوگ‌ها نیز در جهت راست‌به‌چپ آینه می‌شوند.");
            using (ui.Row(new Box { Width = Size.Fill, Gap = 10, Wrap = true, Align = Align.Center }))
            {
                if (ui.Button("ایجاد پروژه", new ButtonOpts { Variant = ButtonVariant.Primary, Icon = Icons.Plus }))
                {
                    ui.Toast("پروژهٔ جدید ایجاد شد", new ToastOpts { Tone = Tone.Success, Description = "می‌توانید همین حالا اعضا را دعوت کنید." });
                }

                if (ui.Button("ارسال دعوت‌نامه", new ButtonOpts { Variant = ButtonVariant.Outline, Icon = Icons.Send }))
                {
                    _inviteOpen = true;
                }

                if (ui.Button("مشاهدهٔ سفارش‌ها", new ButtonOpts { Variant = ButtonVariant.Ghost, Icon = Icons.ShoppingCart }))
                {
                    _page = 2;
                }
            }
        }
    }

    private static void DrawActivityCard(Ui ui)
    {
        using (ui.Card(new Card { Gap = 12 }))
        {
            using (ui.Column(new Box { Gap = 2 }))
            {
                ui.Heading("پیام‌های اخیر", 4);
                ui.Secondary("ردیف‌ها از راست شروع می‌شوند؛ آواتار کنار نام و نشان وضعیت در انتهای ردیف است.");
            }

            for (int i = 0; i < DemoData.Activities.Length; i++)
            {
                ActivityItem item = DemoData.Activities[i];
                using (ui.Id(i))
                using (ui.Row(new Box { Width = Size.Fill, Gap = 12, PadY = 4, Align = Align.Center }))
                {
                    ui.Avatar(item.Name, new AvatarOpts { Size = 36 });
                    using (ui.Column(new Box { Width = Size.Fill, Gap = 1 }))
                    {
                        ui.Text(item.Name, new TextOpts { Font = Font.Medium, NoWrap = true });
                        ui.Text(item.Message, new TextOpts { Size = 12, Color = Color.TextSecondary });
                    }

                    ui.Badge(item.Badge, new BadgeOpts { Tone = item.Tone, Dot = true, Size = ControlSize.Sm });
                }
            }
        }
    }

    private static void DrawProgressCard(Ui ui)
    {
        using (ui.Card(new Card { Gap = 14 }))
        {
            using (ui.Column(new Box { Gap = 2 }))
            {
                ui.Heading("پیشرفت پروژه‌ها", 4);
                ui.Secondary("نوار پیشرفت از سمت راست پر می‌شود و درصد کنار آن نمایش داده می‌شود.");
            }

            for (int i = 0; i < DemoData.Projects.Length; i++)
            {
                ProgressItem item = DemoData.Projects[i];
                ui.Progress(item.Value, new ProgressOpts
                {
                    Label = item.Title,
                    ShowValue = true,
                    Tone = item.Tone,
                });
            }

            ui.Separator();
            using (ui.Row(new Box { Gap = 8, Wrap = true }))
            {
                ui.Badge("۷۲٪ تکمیل", new BadgeOpts { Tone = Tone.Info, Dot = true });
                ui.Badge("۳ پروژهٔ فعال", new BadgeOpts { Tone = Tone.Teal });
                ui.Badge("بدون تأخیر", new BadgeOpts { Tone = Tone.Success, Icon = Icons.CircleCheck });
            }
        }
    }

    private void DrawForms(Ui ui)
    {
        using (ui.Box(new Box { Dir = Dir.Grid, Columns = 2, MinColumnWidth = 330, Gap = 16 }))
        {
            using (ui.Card(new Card { Gap = 14 }))
            {
                using (ui.Column(new Box { Gap = 2 }))
                {
                    ui.Heading("اطلاعات فردی", 4);
                    ui.Secondary("فیلدهای متنی در راست‌به‌چپ از سمت راست شروع می‌شوند و متن دوجهته را پشتیبانی می‌کنند.");
                }

                ui.Input("full-name", ref _fullName, new InputOpts
                {
                    Label = "نام و نام خانوادگی",
                    Placeholder = "مثلاً سارا محمدی",
                    Icon = Icons.User,
                });
                ui.Input("email", ref _email, new InputOpts
                {
                    Label = "ایمیل",
                    Placeholder = "name@example.com",
                    Icon = Icons.Mail,
                });
                ui.Input("phone", ref _phone, new InputOpts
                {
                    Label = "شمارهٔ تماس",
                    Placeholder = "۰۹۱۲ ۰۰۰ ۰۰۰۰",
                    Icon = Icons.Phone,
                });
                ui.Select("city", DemoData.CityNames, ref _city, new SelectOpts
                {
                    Label = "شهر",
                    Searchable = true,
                    Width = Size.Fill,
                });
                ui.DatePicker("birth", ref _birth, new DateOpts
                {
                    Label = "تاریخ تولد",
                    Width = Size.Fill,
                });
            }

            using (ui.Card(new Card { Gap = 14 }))
            {
                using (ui.Column(new Box { Gap = 2 }))
                {
                    ui.Heading("ترجیحات و اعلان‌ها", 4);
                    ui.Secondary("سوییچ‌ها، گزینه‌های رادیویی و اسلایدر در جهت راست‌به‌چپ آینه می‌شوند.");
                }

                ui.Switch("اعلان‌های ایمیلی", ref _notify, new CheckOpts
                {
                    Description = "خبرنامه و رویدادهای مهم",
                });
                ui.Switch("ورود دو مرحله‌ای", ref _twoFactor, new CheckOpts
                {
                    Description = "کد تأیید به شمارهٔ شما ارسال می‌شود",
                });
                ui.Checkbox("عضویت در خبرنامهٔ ماهانه", ref _newsletter);
                ui.Separator();
                ui.Label("راه ارتباطی ترجیحی");
                ui.Radio("پیامک", ref _contact, 0);
                ui.Radio("ایمیل", ref _contact, 1);
                ui.Radio("تماس تلفنی", ref _contact, 2);
                ui.Slider("میزان رضایت از خدمات", ref _satisfaction, 0, 100, new SliderOpts
                {
                    ShowValue = true,
                    Format = "%.0f%%",
                });
            }
        }

        using (ui.Card(new Card { Gap = 12 }))
        {
            using (ui.Column(new Box { Gap = 2 }))
            {
                ui.Heading("علاقه‌مندی‌ها", 4);
                ui.Secondary("برچسب‌ها با کلیک انتخاب می‌شوند و در چیدمان راست‌به‌چپ می‌نشینند.");
            }

            using (ui.Row(new Box { Gap = 8, Wrap = true }))
            {
                for (int i = 0; i < DemoData.InterestNames.Length; i++)
                {
                    bool on = _interests[i];
                    if (ui.Chip(DemoData.InterestNames[i], ref on))
                    {
                        _interests[i] = on;
                    }
                }
            }
        }

        using (ui.Row(new Box { Width = Size.Fill, Gap = 10, Wrap = true, Align = Align.Center }))
        {
            if (ui.Button("ذخیرهٔ اطلاعات", new ButtonOpts
            {
                Variant = ButtonVariant.Primary,
                Icon = Icons.Save,
            }))
            {
                ui.Toast("اطلاعات با موفقیت ذخیره شد", new ToastOpts
                {
                    Description = "تنظیمات حساب شما به‌روز شد.",
                    Tone = Tone.Success,
                    Action = "مشاهده",
                });
            }

            if (ui.Button("بازنشانی", new ButtonOpts
            {
                Variant = ButtonVariant.Outline,
                Icon = Icons.RefreshCw,
            }))
            {
                _fullName = "سارا محمدی";
                _email = "sara@example.com";
                _phone = "۰۹۱۲ ۳۴۵ ۶۷۸۹";
                _city = 0;
                _notify = true;
                _twoFactor = false;
                _newsletter = false;
                _contact = 0;
                _satisfaction = 78f;
            }
        }
    }

    private void DrawOrders(Ui ui)
    {
        using (ui.Card(new Card { Gap = 14 }))
        {
            using (ui.Row(new Box { Width = Size.Fill, Gap = 12, Wrap = true, Align = Align.Center }))
            {
                ui.Search("order-search", ref _search, new InputOpts
                {
                    Label = "جست‌وجو",
                    Placeholder = "نام مشتری یا شهر…",
                    Width = Size.Px(260),
                });
                ui.Select("order-status", DemoData.StatusFilterNames, ref _statusFilter, new SelectOpts
                {
                    Label = "وضعیت",
                    Width = Size.Px(180),
                });
                ui.Spacer();
                if (ui.Button("خروجی CSV", new ButtonOpts
                {
                    Icon = Icons.Download,
                    Variant = ButtonVariant.Outline,
                }))
                {
                    ui.Toast("فایل خروجی آماده شد", new ToastOpts { Tone = Tone.Success });
                }
            }

            int visible = 0;
            for (int i = 0; i < DemoData.Orders.Length; i++)
            {
                if (MatchesOrder(i))
                {
                    visible++;
                }
            }

            if (visible == 0)
            {
                ui.Alert("سفارشی یافت نشد", new AlertOpts
                {
                    Description = "عبارت جست‌وجو یا فیلتر وضعیت را تغییر دهید.",
                    Tone = Tone.Info,
                    Icon = Icons.Search,
                });
            }
            else
            {
                using OpenScope table = ui.Table("orders", DemoData.OrderColumns, new TableOpts
                {
                    Selectable = true,
                    Striped = true,
                });
                if (table)
                {
                    for (int i = 0; i < DemoData.Orders.Length; i++)
                    {
                        if (!MatchesOrder(i))
                        {
                            continue;
                        }

                        OrderRow order = DemoData.Orders[i];
                        if (ui.TableRow(_selectedOrder == i))
                        {
                            _selectedOrder = i;
                        }

                        ui.TableCell();
                        ui.Avatar(order.Name, new AvatarOpts { Size = 26 });
                        ui.Text(order.Name, new TextOpts { Font = Font.Medium, NoWrap = true });
                        ui.TableCellText(order.City);
                        ui.TableCell();
                        ui.Badge(order.Status, new BadgeOpts { Tone = order.Tone, Dot = true, Size = ControlSize.Sm });
                        ui.TableCellText(order.Amount);
                    }
                }
            }

            ui.Secondary($"{visible} سفارش از {DemoData.Orders.Length} سفارش نمایش داده می‌شود");

            if (_selectedOrder >= 0 && _selectedOrder < DemoData.Orders.Length)
            {
                OrderRow selected = DemoData.Orders[_selectedOrder];
                ui.Text($"سفارش انتخاب‌شده: {selected.Name} — {selected.City} — {selected.Amount} تومان", new TextOpts
                {
                    Font = Font.Medium,
                    Size = 13,
                });
            }
        }
    }

    private bool MatchesOrder(int index)
    {
        OrderRow order = DemoData.Orders[index];
        if (_statusFilter > 0 && order.Status != DemoData.StatusFilterNames[_statusFilter])
        {
            return false;
        }

        if (_search.Length == 0)
        {
            return true;
        }

        return order.Name.Contains(_search, StringComparison.Ordinal)
            || order.City.Contains(_search, StringComparison.Ordinal);
    }

    private static void DrawDirection(Ui ui)
    {
        using (ui.Card(new Card { Gap = 12 }))
        {
            ui.Heading("شکل‌دهی و ترتیب دوجهته", 4);
            ui.Secondary("CuiSharp متن فارسی را می‌شکند و حروف را متصل می‌کند؛ نیم‌فاصله و کلمات مرکب درست نمایش داده می‌شوند.");
            ui.Text(
                "می‌توانیم دربارهٔ کیفیت متن و اتصال حروف در فارسی صحبت کنیم؛ کلماتی مانند «سلام»، «لاله» و «می‌شود» با حروف پیوسته رسم می‌شوند و نیم‌فاصله فاصلهٔ دیداری نمی‌سازد.",
                new TextOpts { Size = 15, LineHeight = 1.5f });
            ui.Text(
                "ترکیب فارسی و انگلیسی: نسخهٔ 1.6.1 از CuiSharp در سال 2027 منتشر شد و از چیدمان راست‌به‌چپ پشتیبانی می‌کند.",
                new TextOpts { Size = 15, LineHeight = 1.5f });
            ui.Separator();
            ui.Label("لام‌الف و شکل‌دهی حروف");
            using (ui.Row(new Box { Gap = 20, Align = Align.Center }))
            {
                ui.Text("لا", new TextOpts { Font = Font.Display, Size = 44 });
                ui.Text("لاله", new TextOpts { Font = Font.Display, Size = 44 });
                ui.Text("سلام", new TextOpts { Font = Font.Display, Size = 44 });
            }
            ui.Secondary("حروف فارسی به هم متصل می‌شوند و «لا» به شکل لام‌الف درمی‌آید.");
        }

        using (ui.Box(new Box { Dir = Dir.Grid, Columns = 2, MinColumnWidth = 320, Gap = 16 }))
        {
            using (ui.Card(new Card { Gap = 10 }))
            {
                ui.Heading("جهت تودرتو", 4);
                ui.Secondary("Direction.Rtl از ریشه به ارث می‌رسد و Direction.Ltr آن را برای یک زیر‌درخت برمی‌گرداند.");

                using (ui.Box(new Box { Direction = Direction.Rtl, Width = Size.Fill, Gap = 4 }))
                {
                    ui.Label("RTL — راست‌به‌چپ");
                    ui.Text("این متن از راست شروع می‌شود و به چپ ادامه پیدا می‌کند.", new TextOpts { Size = 14 });
                }

                using (ui.Box(new Box
                {
                    Direction = Direction.Ltr,
                    Width = Size.Fill,
                    Gap = 4,
                    Pad = 10,
                    Border = 1,
                    BorderColor = Color.FromToken(Token.BorderSubtle),
                    Radius = 8,
                }))
                {
                    ui.Label("LTR override");
                    ui.Text("This block overrides Direction to Left-to-right inside an RTL window.", new TextOpts { Size = 14, Direction = Direction.Ltr });
                }

                using (ui.Row(new Box { Direction = Direction.Auto, Width = Size.Fill, Gap = 8 }))
                {
                    ui.Badge("خودکار", new BadgeOpts { Tone = Tone.Teal });
                    ui.Text("جهت این ردیف از نخستین حرف قوی متن فارسی تشخیص داده شده است.");
                }
            }

            using (ui.Card(new Card { Gap = 10 }))
            {
                ui.Heading("اعداد و کد", 4);
                ui.Secondary("کد، اعداد و تاریخ‌ها در چیدمان راست‌به‌چپ چپ‌به‌راست می‌مانند؛ این تفکیک عمدی است.");
                ui.Text("Calendar = 1404/10/12  |  Price = 1,250,000 IRR", new TextOpts
                {
                    Font = Font.Mono,
                    Size = 14,
                    Direction = Direction.Ltr,
                    Width = Size.Fill,
                });
                ui.Text("CuiAppOptions { Direction = Direction.Rtl }", new TextOpts
                {
                    Font = Font.Mono,
                    Size = 14,
                    Direction = Direction.Ltr,
                    Width = Size.Fill,
                });
                ui.Text("دما: ۲۴ درجهٔ سانتی‌گراد — زمان: ۱۴:۳۰", new TextOpts { Size = 14 });
            }
        }
    }

    // ---- 3. Dialog ---------------------------------------------------------

    private void DrawInviteDialog(Ui ui)
    {
        using OpenScope dialog = ui.Dialog("ارسال دعوت‌نامه", ref _inviteOpen, new DialogOpts
        {
            Description = "ایمیل و پیام کوتاه خود را بنویسید تا دعوت‌نامه ارسال شود.",
        });
        if (!dialog)
        {
            return;
        }

        ui.Input("invite-email", ref _inviteEmail, new InputOpts
        {
            Label = "ایمیل مخاطب",
            Placeholder = "name@example.com",
            Icon = Icons.Mail,
            Width = Size.Fill,
        });
        ui.Input("invite-note", ref _inviteNote, new InputOpts
        {
            Label = "پیام کوتاه",
            Placeholder = "به جمع ما خوش آمدید",
            Width = Size.Fill,
        });
        using (ui.DialogFooter())
        {
            if (ui.Button("انصراف###invite-cancel"))
            {
                _inviteOpen = false;
            }

            if (ui.Button("تأیید و ارسال", new ButtonOpts
            {
                Variant = ButtonVariant.Primary,
                Icon = Icons.Send,
            }))
            {
                _inviteOpen = false;
                ui.Toast("دعوت‌نامه ارسال شد", new ToastOpts
                {
                    Description = _inviteEmail,
                    Tone = Tone.Success,
                });
            }
        }
    }
}

// ---- 4. Persian date names -------------------------------------------------

internal static class PersianText
{
    // CUI calendars start their weeks on Monday.
    public static Localization Create() => new()
    {
        Months = ["ژانویه", "فوریه", "مارس", "آوریل", "مه", "ژوئن",
                  "ژوئیه", "اوت", "سپتامبر", "اکتبر", "نوامبر", "دسامبر"],
        MonthsShort = ["ژان", "فور", "مار", "آور", "مه", "ژوئن",
                       "ژوئیه", "اوت", "سپت", "اکت", "نوا", "دسا"],
        Weekdays = ["دوشنبه", "سه‌شنبه", "چهارشنبه", "پنجشنبه", "جمعه", "شنبه", "یکشنبه"],
        WeekdaysShort = ["دو", "سه", "چهار", "پنج", "جمعه", "شنبه", "یک"],
        WeekdaysMin = ["۲ش", "۳ش", "۴ش", "۵ش", "ج", "ش", "ی"],
        Today = "امروز",
        DayFirst = true,
    };
}

// ---- 5. Demo data ----------------------------------------------------------

internal readonly record struct ActivityItem(string Name, string Message, string Badge, Tone Tone);

internal readonly record struct ProgressItem(string Title, float Value, Tone Tone);

internal readonly record struct OrderRow(string Name, string City, string Status, string Amount, Tone Tone);

internal static class DemoData
{
    public static readonly string[] TabNames = ["نمای کلی", "فرم‌ها", "جدول سفارش‌ها", "متن و جهت"];

    public static readonly string[] TabIcons =
    [
        Icons.LayoutDashboard, Icons.SquarePen, Icons.Grid3x3, Icons.Type,
    ];

    public static readonly string[] InterestNames =
    [
        "فناوری", "طراحی", "کتاب", "سفر", "ورزش", "موسیقی", "هنر",
    ];

    public static readonly string[] CityNames =
    [
        "تهران", "مشهد", "اصفهان", "شیراز", "تبریز", "رشت", "کرج",
    ];

    public static readonly string[] StatusFilterNames = ["همه", "فعال", "در انتظار", "لغو شده"];

    public static readonly ActivityItem[] Activities =
    [
        new("سارا محمدی", "فایل طراحی صفحهٔ اصلی را فرستاد.", "جدید", Tone.Info),
        new("امیر رضایی", "گزارش فروش هفتگی آماده است.", "در حال بررسی", Tone.Warning),
        new("نگار کریمی", "جلسهٔ فردا به ساعت ۱۰ منتقل شد.", "انجام شد", Tone.Success),
        new("حسین موسوی", "درخواست دسترسی به پروژه ثبت شد.", "در انتظار", Tone.Warning),
    ];

    public static readonly ProgressItem[] Projects =
    [
        new("طراحی رابط کاربری", 0.72f, Tone.Info),
        new("توسعهٔ هسته", 0.45f, Tone.Warning),
        new("آزمون و انتشار", 0.90f, Tone.Success),
    ];

    public static readonly OrderRow[] Orders =
    [
        new("سارا محمدی", "تهران", "فعال", "۲,۴۵۰,۰۰۰", Tone.Success),
        new("امیر رضایی", "مشهد", "در انتظار", "۱,۲۰۰,۰۰۰", Tone.Warning),
        new("نگار کریمی", "اصفهان", "فعال", "۳,۸۹۰,۰۰۰", Tone.Success),
        new("حسین موسوی", "شیراز", "لغو شده", "۹۸۰,۰۰۰", Tone.Danger),
        new("مریم احمدی", "تبریز", "فعال", "۲,۱۰۰,۰۰۰", Tone.Success),
        new("علی نوری", "رشت", "در انتظار", "۶۴۰,۰۰۰", Tone.Warning),
    ];

    public static readonly TableColumn[] OrderColumns =
    [
        new("نام مشتری", Size.Fill, Sortable: true),
        new("شهر", Size.Px(130)),
        new("وضعیت", Size.Px(150)),
        new("مبلغ (تومان)", Size.Px(170), TextAlign.End, Sortable: true),
    ];
}
