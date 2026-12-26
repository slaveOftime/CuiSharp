namespace CuiSharp.Tests;

public class ValueTypeTests
{
    [Fact]
    public void SizesCompareByTheirMeaningAndWorkAsDictionaryKeys()
    {
        Dictionary<Size, string> values = new() { [Size.Px(42)] = "fixed" };
        Assert.Equal("fixed", values[Size.Px(42)]);
        Assert.True(Size.Fill == Size.Grow(1));
        Assert.True(Size.Px(42) != Size.Percent(42));
        Assert.Equal(Size.Fill.GetHashCode(), Size.Grow(1).GetHashCode());
    }

    [Fact]
    public void RectangleEqualityIncludesPositionAndDimensions()
    {
        RectF first = new(1, 2, 3, 4);
        Assert.True(first == new RectF(1, 2, 3, 4));
        Assert.True(first != new RectF(1, 2, 4, 3));
        Assert.True(first != new RectF(2, 1, 3, 4));
        Assert.Equal(first.GetHashCode(), new RectF(1, 2, 3, 4).GetHashCode());
    }

    [Fact]
    public void ValidCalendarDatesRoundTripWithoutNativeOrAFrame()
    {
        DateOnly leap = new(2024, 2, 29);
        Date date = leap;
        Assert.Equal(leap, date.ToDateOnly());
        Assert.Equal(leap, (DateOnly)date);
        Assert.True(date == new Date(2024, 2, 29));
        Assert.True(date != new Date(2024, 3, 1));
        Assert.Equal(date.GetHashCode(), new Date(2024, 2, 29).GetHashCode());
        Assert.Throws<ArgumentOutOfRangeException>(() => default(Date).ToDateOnly());
    }

    [Fact]
    public void TodayIsALocalCalendarDateWithoutAUi()
    {
        DateOnly before = DateOnly.FromDateTime(DateTime.Now);
        Date date = Date.Today;
        DateOnly after = DateOnly.FromDateTime(DateTime.Now);
        Assert.InRange(date.ToDateOnly(), before, after);
    }
}
