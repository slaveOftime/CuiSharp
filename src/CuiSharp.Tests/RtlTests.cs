using CuiSharp.Testing;

namespace CuiSharp.Tests;

[Collection("ProcessWindowState")]
public class RtlTests
{
    [Fact]
    public void RootDirectionMirrorsRowsAndClicks()
    {
        bool first = false;
        bool second = false;
        using TestApp app = TestApp.Start(ui =>
        {
            using (ui.Row(new() { Width = Size.Fill }))
            {
                if (ui.Button("First"))
                {
                    first = true;
                }

                if (ui.Button("Second"))
                {
                    second = true;
                }
            }
        }, 320, 200, direction: Direction.Rtl);

        RectF firstRect = app.Tree.Find("First").Rect;
        RectF secondRect = app.Tree.Find("Second").Rect;
        Assert.True(firstRect.X > secondRect.X, $"first={firstRect} second={secondRect}");

        app.FindButton("First").Click();
        Assert.True(first);
        Assert.False(second);
    }

    [Fact]
    public void LtrOverridesAnRtlParent()
    {
        using TestApp app = TestApp.Start(ui =>
        {
            using (ui.Row(new() { Width = Size.Fill }))
            {
                using (ui.Box(new() { Id = "ltr", Direction = Direction.Ltr }))
                using (ui.Row(new() { Width = Size.Px(200) }))
                {
                    ui.Button("First");
                    ui.Button("Second");
                }
            }
        }, 320, 200, direction: Direction.Rtl);

        RectF firstRect = app.Tree.Find("First").Rect;
        RectF secondRect = app.Tree.Find("Second").Rect;
        Assert.True(firstRect.X < secondRect.X, $"first={firstRect} second={secondRect}");
    }

    [Fact]
    public void AutoUsesTheFirstStrongPersianCharacter()
    {
        using TestApp app = TestApp.Start(ui =>
        {
            using (ui.Row(new() { Width = Size.Fill, Direction = Direction.Auto }))
            {
                using (ui.Box(new() { Id = "lead", Width = Size.Px(80), Height = Size.Px(20) }))
                {
                }

                ui.Text("سلام");
            }
        }, 320, 120);

        // With CUI_TEXT_SHAPING compiled in, the row finds its Persian strong character and
        // mirrors; without it AUTO resolves to LTR and the leading box stays at the left.
        RectF lead = app.Tree.Find("lead").Rect;
        Assert.True(lead.X > 160, $"lead={lead}");
    }

    [Fact]
    public void ArabicLamAlefIsShapedWhenAFaceCoversIt()
    {
        string? path = ArabicFace();
        if (path is null)
        {
            return;
        }

        using CuiSurface surface = CuiSurface.Create(320, 100);
        surface.BeginFrame();
        Font font = surface.Ui.LoadFont(path);
        Assert.True((int)font >= 0);
        surface.Ui.SetFont(Font.Body, font);
        float la = surface.Ui.MeasureText("لا", 32).Width;
        float separate = surface.Ui.MeasureText("ل", 32).Width + surface.Ui.MeasureText("ا", 32).Width;
        surface.EndFrame();

        // A lam-alef ligature is narrower than the two joined forms drawn one after the other.
        Assert.True(la < separate * 0.85f, $"la={la} separate={separate}");
    }

    [DesktopFact]
    public void ManualWindowLoopMirrorsWithAppDirection()
    {
        using CuiApp? app = CuiApp.Create(new CuiAppOptions
        {
            Width = 320,
            Height = 200,
            Hidden = true,
            Renderer = Renderer.Software,
            Continuous = true,
            Direction = Direction.Rtl,
        });
        Assert.NotNull(app);
        Assert.True(app.Frame());
        DrawButtons(app.Ui);
        Assert.True(app.Frame());

        float firstX = app.Ui.RectOf("First").X;
        float secondX = app.Ui.RectOf("Second").X;
        Assert.True(firstX > secondX, $"first={firstX} second={secondX}");
    }

    [DesktopFact]
    public void RunWindowMirrorsWithAppDirection()
    {
        float firstX = 0;
        float secondX = 0;
        int frames = 0;
        CuiWindow? window = null;
        using Timer watchdog = new(_ =>
        {
            try
            {
                window?.RequestClose();
            }
            catch (ObjectDisposedException)
            {
            }
        }, null, TimeSpan.FromSeconds(10), Timeout.InfiniteTimeSpan);

        int code = CuiApp.Run(new CuiAppOptions
        {
            Width = 320,
            Height = 200,
            Hidden = true,
            Renderer = Renderer.Software,
            Continuous = true,
            Direction = Direction.Rtl,
            WindowCreated = created => window = created,
        }, ui =>
        {
            DrawButtons(ui);
            frames++;
            if (frames == 3)
            {
                firstX = ui.RectOf("First").X;
                secondX = ui.RectOf("Second").X;
                window?.RequestClose();
            }
        });

        Assert.Equal(0, code);
        Assert.True(firstX > secondX, $"first={firstX} second={secondX}");
    }

    [DesktopFact]
    public void ManualDirectionRootKeepsPercentageHeightsAtTheViewportEvenAfterResize()
    {
        foreach (Direction direction in new[] { Direction.Inherit, Direction.Ltr, Direction.Rtl, Direction.Auto })
        {
            using CuiApp? app = CuiApp.Create(new CuiAppOptions
            {
                Width = 320,
                Height = 200,
                Hidden = true,
                Renderer = Renderer.Software,
                Continuous = true,
                Direction = direction,
            });
            Assert.NotNull(app);
            float firstHeight = 0;
            foreach (int height in new[] { 200, 300 })
            {
                app.SetSize(320, height);
                float viewportHeight = 0;
                for (int frame = 0; frame < 2; frame++)
                {
                    Assert.True(app.Frame());
                    viewportHeight = app.Ui.ViewportSize().Y;
                    DrawOverflow(app.Ui, viewportHeight);
                }
                Assert.True(app.Frame());

                RectF rect = app.Ui.RectOf("half");
                Assert.Equal(viewportHeight / 2, rect.H);
                Assert.Equal(0f, rect.Y);
                if (firstHeight == 0)
                {
                    firstHeight = viewportHeight;
                }
                else
                {
                    Assert.NotEqual(firstHeight, viewportHeight);
                }
            }
        }
    }

    [DesktopFact]
    public void RunDirectionRootKeepsPercentageHeightsAtTheViewportWithOverflowingContent()
    {
        foreach (Direction direction in new[] { Direction.Inherit, Direction.Ltr, Direction.Rtl, Direction.Auto })
        {
            float viewportHeight = 0;
            RectF rect = default;
            int frames = 0;
            CuiWindow? window = null;
            using Timer watchdog = new(_ =>
            {
                try
                {
                    window?.RequestClose();
                }
                catch (ObjectDisposedException)
                {
                }
            }, null, TimeSpan.FromSeconds(10), Timeout.InfiniteTimeSpan);

            int code = CuiApp.Run(new CuiAppOptions
            {
                Width = 320,
                Height = 200,
                Hidden = true,
                Renderer = Renderer.Software,
                Continuous = true,
                Direction = direction,
                WindowCreated = created => window = created,
            }, ui =>
            {
                viewportHeight = ui.ViewportSize().Y;
                DrawOverflow(ui, viewportHeight);
                if (++frames == 3)
                {
                    rect = ui.RectOf("half");
                    window?.RequestClose();
                }
            });

            Assert.Equal(0, code);
            Assert.Equal(viewportHeight / 2, rect.H);
            Assert.Equal(0f, rect.Y);
        }
    }

    private static void DrawOverflow(Ui ui, float viewportHeight)
    {
        using (ui.Box(new() { Id = "half", Height = Size.Percent(50) }))
        {
        }
        using (ui.Box(new() { Height = Size.Px(viewportHeight * 2) }))
        {
        }
    }

    private static void DrawButtons(Ui ui)
    {
        using (ui.Row(new() { Width = Size.Fill }))
        {
            ui.Button("First");
            ui.Button("Second");
        }
    }

    private static string? ArabicFace()
    {
        foreach (string candidate in new[]
        {
            @"C:\Windows\Fonts\tahoma.ttf",
            "/usr/share/fonts/truetype/noto/NotoSansArabic-Regular.ttf",
            "/usr/share/fonts/google-noto/NotoSansArabic-Regular.ttf",
            "/System/Library/Fonts/Supplemental/GeezaPro.ttc",
        })
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }
}
