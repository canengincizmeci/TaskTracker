using Microsoft.EntityFrameworkCore;
using Npgsql;
using TaskTracker.Core.Localization;
using Xunit;

namespace TaskTracker.Tests;

public sealed class ApplicationLanguageTests
{
    [Theory]
    [InlineData("en", "en")]
    [InlineData("en-GB", "en")]
    [InlineData("TR-tr", "tr")]
    [InlineData(" tr ", "tr")]
    [InlineData("fr", null)]
    [InlineData("tr_TR", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void SupportsEnglishAndTurkishLanguageTagsOnly(string? input, string? expected) =>
        Assert.Equal(expected, ApplicationLanguage.Normalize(input));

    [PostgreSqlFact]
    public async Task UpgradePreservesExistingAccountAndEnforcesSupportedLocales()
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync("20261204191815_LinkSubTaskAssignmentActivity");
        await using var db = database.CreateContext();

        await db.Database.MigrateAsync();
        var user = await db.Users.SingleAsync(user => user.Id == 1);
        Assert.Equal("pg-user1", user.UserName);
        Assert.Null(user.PreferredLanguage);

        user.PreferredLanguage = "tr";
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        user = await db.Users.SingleAsync(user => user.Id == 1);
        Assert.Equal("tr", user.PreferredLanguage);

        user.PreferredLanguage = "fr";
        var failure = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal(PostgresErrorCodes.CheckViolation, Assert.IsType<PostgresException>(failure.InnerException).SqlState);
    }
}
