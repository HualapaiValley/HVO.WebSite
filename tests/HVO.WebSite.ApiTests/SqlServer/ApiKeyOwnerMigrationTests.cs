using HVO.DataModels.Models.V9;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HVO.WebSite.ApiTests.SqlServer;

[TestClass, TestCategory("Integration"), TestCategory("SqlServerIntegration"), DoNotParallelize]
public sealed class ApiKeyOwnerMigrationTests
{
    [TestMethod]
    public async Task UpgradeAndRollbackPreserveExistingOwnerAndKeyRelationship()
    {
        const string prior = "20261004050923_PreservePowerObservationIdentity";
        const string subject = "fb481dfa-2c15-4344-a423-0b162dfe04a3";
        var ownerId = Guid.NewGuid();
        await using var database = await SqlServerDatabase.CreateAsync(prior);
        await using var db = database.CreateContext();

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO [v9].[ApiKeyOwner] ([Id], [EntraObjectId], [CreatedAt])
            VALUES ({ownerId}, {subject}, SYSUTCDATETIME());
            """);
        var key = new ApiKey
        {
            Id = Guid.NewGuid(),
            OwnerId = ownerId,
            KeyHash = new string('a', 64),
            Name = "Migration test",
            Type = ApiKeyType.User,
            IsActive = true,
            CreatedAt = DateTime.UtcNow,
        };
        db.ApiKeys.Add(key);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        await db.Database.MigrateAsync();
        var current = await db.ApiKeys.AsNoTracking().Include(k => k.Owner).SingleAsync(k => k.Id == key.Id);
        Assert.AreEqual(subject, current.Owner!.SubjectId);
        Assert.AreEqual(ownerId, current.Owner.Id);
        Assert.IsTrue(current.Owner.IsEnabled, "Existing owners remain enabled after upgrade.");

        await db.GetService<IMigrator>().MigrateAsync(prior);
        var original = await db.Database.SqlQuery<string>($"""
            SELECT o.EntraObjectId AS [Value]
            FROM [v9].[ApiKeyOwner] o
            JOIN [v9].[ApiKey] k ON k.OwnerId = o.Id
            WHERE o.Id = {ownerId} AND k.Id = {key.Id}
            """).SingleAsync();
        Assert.AreEqual(subject, original);
    }
}
