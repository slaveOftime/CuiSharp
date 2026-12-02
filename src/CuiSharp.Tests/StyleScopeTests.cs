namespace CuiSharp.Tests;

/// <summary>
/// <c>ui.OverrideStyle()</c>: the frame's tokens borrowed for a block. Every assertion is on what the
/// block did — the size a control measured, the pixels a token painted, the value that came back
/// afterwards — because a scope that only round-trips its own writes proves nothing.
/// </summary>
public class StyleScopeTests
{
    [Fact]
    public void OnlyTheWidgetsInsideTheBlockAreRestyled()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using CuiSurface surface = CuiSurface.Create(240, 240);

        void Frame()
        {
            surface.BeginFrame();
            Ui ui = surface.Ui;
            ui.Button("above");
            using (StyleScope style = ui.OverrideStyle())
            {
                style.ControlMd = 18;
                ui.Button("scoped");
            }
            ui.Button("below");
            surface.EndFrame();
        }

        Frame();
        Frame();

        RectF above = surface.Ui.RectOf("above");
        RectF scoped = surface.Ui.RectOf("scoped");
        RectF below = surface.Ui.RectOf("below");

        Assert.True(above.H > 0 && below.H > 0 && scoped.H > 0, "a button measured nothing");
        Assert.Equal(18f, scoped.H, 1);
        Assert.Equal(above.H, below.H);
        Assert.True(scoped.H < above.H, $"the scoped button measured {scoped.H}, the same as outside the block");
    }

    [Fact]
    public void ATokenTheBlockChangedPaintsOnlyInsideIt()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // A colour no theme ships: a pixel carrying it can only have come from the scoped assignment.
        Color brand = new(0x12, 0x34, 0x56);

        using CuiSurface surface = CuiSurface.Create(120, 120);
        byte[] pixels = new byte[surface.PixelWidth * surface.PixelHeight * 4];

        for (int frame = 0; frame < 2; frame++)
        {
            surface.Draw(ui =>
            {
                using (StyleScope style = ui.OverrideStyle())
                {
                    style[Token.Accent] = brand;
                    using (ui.Box(new Box { Height = 40, Bg = Color.Accent }))
                    {
                        ui.Text(" ");
                    }
                }

                using (ui.Box(new Box { Height = 40, Bg = Color.Accent }))
                {
                    ui.Text(" ");
                }
            }, pixels, PixelFormat.Rgba);
        }

        Assert.Empty(surface.Faults);
        Assert.True(RowHas(surface, pixels, brand, 20), "the block did not paint the accent it assigned");
        Assert.False(RowHas(surface, pixels, brand, 60), "the accent outlived the block that assigned it");
    }

    [Fact]
    public void ANestedBlockStartsFromTheOuterTokensAndRestoresThem()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        float innerRadius = 0, innerControl = 0, outerRadius = 0, outerControl = 0, seenInside = 0, after = 0;
        float restoredControl = 0;
        float outerHeading = 0, innerHeading = 0;

        using CuiSurface surface = CuiSurface.Create(200, 120);
        byte[] pixels = new byte[surface.PixelWidth * surface.PixelHeight * 4];

        surface.Draw(ui =>
        {
            using (StyleScope outer = ui.OverrideStyle())
            {
                outer.RadiusControl = 2;
                outer.ControlMd = 20;
                outer.SetHeading(1, 24);

                using (StyleScope inner = ui.OverrideStyle())
                {
                    innerRadius = inner.RadiusControl;
                    innerHeading = inner.GetHeading(1);
                    inner.ControlMd = 50;
                    innerControl = inner.ControlMd;

                    // The scope and ui.Style are two doors into one theme.
                    seenInside = ui.Style.ControlMd;
                }

                outerRadius = outer.RadiusControl;
                outerHeading = outer.GetHeading(1);
                restoredControl = outer.ControlMd;

                // The inner write is gone, so the outer variable is the innermost scope again.
                outer.ControlMd = 22;
                outerControl = ui.Style.ControlMd;
            }

            after = ui.Style.ControlMd;
        }, pixels);

        Assert.Empty(surface.Faults);
        Assert.Equal(2f, innerRadius);
        Assert.Equal(24f, innerHeading);
        Assert.Equal(50f, innerControl);
        Assert.Equal(50f, seenInside);
        Assert.Equal(2f, outerRadius);
        Assert.Equal(24f, outerHeading);
        Assert.Equal(20f, restoredControl);
        Assert.Equal(22f, outerControl);
        Assert.Equal(36f, after);
    }

    [Fact]
    public void WritingAnOuterBlockWhileAnInnerOneIsOpenIsRefused()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        Exception? refused = null;
        float afterRefusal = 0, afterInner = 0;

        using CuiSurface surface = CuiSurface.Create(200, 120);
        byte[] pixels = new byte[surface.PixelWidth * surface.PixelHeight * 4];

        surface.Draw(ui =>
        {
            using StyleScope outer = ui.OverrideStyle();
            outer.ControlMd = 20;

            using (StyleScope inner = ui.OverrideStyle())
            {
                inner.ControlMd = 40;
                try
                {
                    outer.ControlMd = 24;
                }
                catch (InvalidOperationException error)
                {
                    refused = error;
                }

                afterRefusal = ui.Style.ControlMd;
            }

            afterInner = ui.Style.ControlMd;
        }, pixels);

        Assert.Empty(surface.Faults);
        Assert.Contains("innermost", Assert.IsType<InvalidOperationException>(refused).Message, StringComparison.Ordinal);
        Assert.Equal(40f, afterRefusal);  // the refused write changed nothing
        Assert.Equal(20f, afterInner);    // and the outer block still owns the tokens
    }

    [Fact]
    public void ClosingAScopeOutOfOrderIsRefusedAndCanBeRetried()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        Exception? refused = null;
        float after = 0;

        using CuiSurface surface = CuiSurface.Create(200, 120);
        byte[] pixels = new byte[surface.PixelWidth * surface.PixelHeight * 4];

        surface.Draw(ui =>
        {
            StyleScope first = ui.OverrideStyle();
            first.ControlMd = 20;
            StyleScope second = ui.OverrideStyle();
            second.ControlMd = 40;

            try
            {
                first.Dispose();   // second is still open above it
            }
            catch (InvalidOperationException error)
            {
                refused = error;
            }

            second.Dispose();
            first.Dispose();       // the retry closes what the refusal kept open
            after = ui.Style.ControlMd;
        }, pixels);

        Assert.Empty(surface.Faults);
        Assert.NotNull(refused);
        Assert.Equal(36f, after);
    }

    [Fact]
    public void ABlockThatThrowsStillPutsTheTokensBack()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        float radius = 0;

        using CuiSurface surface = CuiSurface.Create(200, 120);
        byte[] pixels = new byte[surface.PixelWidth * surface.PixelHeight * 4];

        surface.Draw(ui =>
        {
            try
            {
                using StyleScope style = ui.OverrideStyle();
                style.RadiusControl = 2;
                throw new InvalidOperationException("the body gave up");
            }
            catch (InvalidOperationException)
            {
                // The app's own failure, not the scope's.
            }

            radius = ui.Style.RadiusControl;
        }, pixels);

        Assert.Empty(surface.Faults);
        Assert.Equal(10f, radius);
    }

    [Fact]
    public void ABorrowedStyleCostsNothingPerFrame()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using CuiSurface surface = CuiSurface.Create(200, 120);

        void Frame()
        {
            surface.BeginFrame();
            Ui ui = surface.Ui;
            using (StyleScope a = ui.OverrideStyle())
            {
                a.ControlMd = 20;
                ui.Button("a");
            }

            using (StyleScope b = ui.OverrideStyle())
            {
                b.ControlMd = 21;
                ui.Button("b");
            }

            using (StyleScope c = ui.OverrideStyle())
            {
                c.ControlMd = 22;
                c[Token.Accent] = Color.Rgb(0x123456);
                ui.Button("c");
            }

            surface.EndFrame();
        }

        for (int i = 0; i < 4; i++)
        {
            Frame();
        }

        Assert.Equal(0, surface.LastFrame.AllocatedBytes);
    }

    [Fact]
    public void AClosedScopeCannotAccessOrCloseTheNextScopeAtTheSameDepth()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using CuiSurface surface = CuiSurface.Create(200, 120);
        surface.BeginFrame();
        Ui ui = surface.Ui;
        StyleScope stale = ui.OverrideStyle();
        stale.ControlMd = 20;
        stale.Dispose();

        Exception? read = null, write = null;
        using (StyleScope current = ui.OverrideStyle())
        {
            current.ControlMd = 40;
            try
            { _ = stale.ControlMd; }
            catch (InvalidOperationException error) { read = error; }
            try
            { stale.ControlMd = 24; }
            catch (InvalidOperationException error) { write = error; }
            stale.Dispose();
            Assert.Equal(40f, current.ControlMd);
        }
        surface.EndFrame();

        Assert.Contains("closed", Assert.IsType<InvalidOperationException>(read).Message, StringComparison.Ordinal);
        Assert.Contains("closed", Assert.IsType<InvalidOperationException>(write).Message, StringComparison.Ordinal);
        Assert.Equal(36f, ui.Style.ControlMd);
    }

    [Fact]
    public void EndingTheFrameRestoresUnclosedOverridesBeforePaintAndInvalidatesTheirHandles()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using CuiSurface surface = CuiSurface.Create(200, 120);
        surface.BeginFrame();
        Ui ui = surface.Ui;
        float original = ui.Style.ControlMd;
        float? painted = null;
        StyleScope outer = ui.OverrideStyle();
        outer.ControlMd = 20;
        StyleScope inner = ui.OverrideStyle();
        inner.ControlMd = 40;
        ui.Canvas("read-style", Size.Fill, 40, (paint, _) => painted = paint.Style.ControlMd);
        surface.EndFrame();

        Assert.Empty(surface.Faults);
        Assert.Equal(original, painted);
        surface.BeginFrame();
        using (StyleScope current = surface.Ui.OverrideStyle())
        {
            Assert.Equal(original, current.ControlMd);
            current.ControlMd = 30;
            outer.Dispose();
            inner.Dispose();
            Assert.Equal(30f, current.ControlMd);
        }
        surface.EndFrame();
    }

    [Fact]
    public void AnOverrideCannotOpenBetweenFramesOrDuringPaint()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using CuiSurface surface = CuiSurface.Create(200, 120);
        Assert.Throws<InvalidOperationException>(() =>
        {
            using StyleScope style = surface.Ui.OverrideStyle();
        });

        Exception? refused = null;
        surface.BeginFrame();
        surface.Ui.Canvas("paint", Size.Fill, 40, (paint, _) =>
        {
            try
            { using StyleScope style = paint.OverrideStyle(); }
            catch (InvalidOperationException error) { refused = error; }
        });
        surface.EndFrame();

        Assert.Empty(surface.Faults);
        Assert.Contains("widget-building", Assert.IsType<InvalidOperationException>(refused).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AThemeSwitchCannotCaptureTemporaryTokensIntoTheNextFrame()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using CuiSurface surface = CuiSurface.Create(200, 120);
        surface.BeginFrame();
        Ui ui = surface.Ui;
        Theme original = ui.Theme;
        Theme next = original == Theme.Dark ? Theme.Light : Theme.Dark;
        Exception? refused = null;
        using (StyleScope style = ui.OverrideStyle())
        {
            style.RadiusControl = 2;
            try
            { ui.Theme = next; }
            catch (InvalidOperationException error) { refused = error; }
            Assert.Equal(original, ui.Theme);
            Assert.Equal(2f, style.RadiusControl);
        }

        Assert.Contains("close the OverrideStyle", Assert.IsType<InvalidOperationException>(refused).Message, StringComparison.Ordinal);
        ui.Theme = next;
        surface.EndFrame();
        surface.BeginFrame();
        Assert.Equal(next, surface.Ui.Theme);
        Assert.Equal(10f, surface.Ui.Style.RadiusControl);
        surface.EndFrame();
    }

    [Fact]
    public void ATokenReadWhilePaintingSeesTheAppTokensNotTheBlocks()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // CUI resolves some tokens when it paints — a focus ring, a shadow, an underline — and paint
        // runs at the end of the frame, after the block closed. Pinning that here is what keeps the
        // docs from promising a scope it cannot keep.
        Color brand = new(0x12, 0x34, 0x56);
        Color inPaint = default, outside = default;

        using CuiSurface surface = CuiSurface.Create(200, 120);
        byte[] pixels = new byte[surface.PixelWidth * surface.PixelHeight * 4];

        surface.Draw(ui =>
        {
            using (StyleScope style = ui.OverrideStyle())
            {
                style[Token.Accent] = brand;
                ui.Canvas("painted", Size.Fill, 40, (canvas, _) => inPaint = canvas.Style[Token.Accent]);
            }

            outside = ui.Style[Token.Accent];
        }, pixels);

        Assert.Empty(surface.Faults);
        Assert.NotEqual(brand, inPaint);
        Assert.Equal(outside, inPaint);
    }

    private static bool RowHas(CuiSurface surface, byte[] pixels, Color color, int y)
    {
        int start = y * surface.PixelWidth * 4;
        for (int x = 0; x < surface.PixelWidth; x++)
        {
            int i = start + x * 4;
            if (pixels[i] == color.R && pixels[i + 1] == color.G && pixels[i + 2] == color.B)
            {
                return true;
            }
        }

        return false;
    }
}
