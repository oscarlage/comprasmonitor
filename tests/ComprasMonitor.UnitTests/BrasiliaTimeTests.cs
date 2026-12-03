using ComprasMonitor.Web.Infrastructure;

namespace ComprasMonitor.UnitTests;

public class BrasiliaTimeTests
{
    [Fact]
    public void ToUtc_ConvertsBrasiliaLocalToUtc()
    {
        // Brasília é UTC-3 fixo (Brasil aboliu horário de verão em 2019).
        var local = new DateTime(2026, 9, 18, 9, 0, 0);
        var utc = BrasiliaTime.ToUtc(local);
        Assert.Equal(new DateTimeOffset(2026, 9, 18, 12, 0, 0, TimeSpan.Zero), utc);
    }

    [Fact]
    public void Format_And_ToUtc_AreRoundTrippable()
    {
        var original = new DateTime(2026, 12, 25, 20, 30, 0);
        var utc = BrasiliaTime.ToUtc(original);
        Assert.Equal("25/12/2026 20:30", BrasiliaTime.Format(utc));
    }
}
