using Xunit;

namespace Regram.Tests;

public class SmokeTests
{
    [Fact]
    public void TestRunnerWorks()
    {
        Assert.Equal(4, 2 + 2);
    }

    [Fact]
    public void SQLiteCanOpenInMemoryDatabase()
    {
        SQLitePCL.Batteries_V2.Init();

        var result = SQLitePCL.raw.sqlite3_open(":memory:", out var db);
        using (db)
        {
            Assert.Equal(SQLitePCL.raw.SQLITE_OK, result);
        }
    }
}
