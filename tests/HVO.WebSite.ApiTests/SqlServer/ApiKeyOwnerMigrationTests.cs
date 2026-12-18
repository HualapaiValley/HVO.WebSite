using System.Net;
using HVO.WebSite.v9.Middleware;
using HVO.DataModels.Models.V9;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HVO.WebSite.ApiTests.SqlServer;

[TestClass, TestCategory("Integration"), TestCategory("SqlServerIntegration"), DoNotParallelize]
public sealed class ApiKeyOwnerMigrationTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DisabledThenDeletedOwnerCannotAuthenticateOnWarmOrColdHost(bool bearer)
    {
        await using var database = await SqlServerDatabase.CreateAsync();
        await using var db = database.CreateContext();
        var owner = new ApiKeyOwner { Id = Guid.NewGuid(), SubjectId = "fixture-owner" };
        var userKey = CreateKey("hvo_fixture-user", ApiKeyType.User);
        userKey.Owner = owner;
        var systemKey = CreateKey("hvo_fixture-system", ApiKeyType.System);
        db.ApiKeys.AddRange(userKey, systemKey);
        await db.SaveChangesAsync();

        using var warm = new IngestTrustTestFactory { ContextFactory = () => database.CreateContext() };
        using var warmClient = warm.CreateClient();
        using var disableProbe = new IngestTrustTestFactory { ContextFactory = () => database.CreateContext() };
        using var disableClient = disableProbe.CreateClient();
        await AssertStatusAsync(warmClient, "hvo_fixture-user", HttpStatusCode.OK);
        await AssertStatusAsync(disableClient, "hvo_fixture-user", HttpStatusCode.OK);
        var validUse = await LastUsedAsync();
        Assert.IsNotNull(validUse);

        // The old owner stays enabled while the key moves to a disabled owner.
        // A warm lookup must check the current key-to-owner association.
        var disabledOwner = new ApiKeyOwner { Id = Guid.NewGuid(), SubjectId = "disabled-fixture-owner", IsEnabled = false };
        db.ApiKeyOwners.Add(disabledOwner);
        userKey.Owner = disabledOwner;
        await db.SaveChangesAsync();
        await AssertStatusAsync(disableClient, "hvo_fixture-user", HttpStatusCode.Unauthorized);
        Assert.AreEqual(validUse, await LastUsedAsync());
        userKey.Owner = owner;
        await db.SaveChangesAsync();
        await AssertStatusAsync(disableClient, "hvo_fixture-user", HttpStatusCode.OK);
        validUse = await LastUsedAsync();

        owner.IsEnabled = false;
        await db.SaveChangesAsync();
        await AssertStatusAsync(disableClient, "hvo_fixture-user", HttpStatusCode.Unauthorized);
        Assert.AreEqual(validUse, await LastUsedAsync());

        // Let the migrated database apply ON DELETE SET NULL.
        await db.ApiKeyOwners.Where(candidate => candidate.Id == owner.Id).ExecuteDeleteAsync();
        Assert.IsNull(await db.ApiKeys.Where(key => key.Id == userKey.Id).Select(key => key.OwnerId).SingleAsync());

        using var cold = new IngestTrustTestFactory { ContextFactory = () => database.CreateContext() };
        using var coldClient = cold.CreateClient();
        foreach (var client in new[] { warmClient, coldClient })
        {
            await AssertStatusAsync(client, "hvo_fixture-user", HttpStatusCode.Unauthorized);
            Assert.AreEqual(validUse, await LastUsedAsync());
            await AssertStatusAsync(client, "hvo_fixture-system", HttpStatusCode.OK);
        }

        Task<DateTime?> LastUsedAsync() => db.ApiKeys.Where(key => key.Id == userKey.Id)
            .Select(key => key.LastUsedAt).SingleAsync();

        async Task AssertStatusAsync(HttpClient client, string key, HttpStatusCode expected)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/power/readings/recent");
            if (bearer)
                request.Headers.Authorization = new("Bearer", key);
            else
                request.Headers.Add("X-Api-Key", key);
            using var response = await client.SendAsync(request);
            Assert.AreEqual(expected, response.StatusCode);
        }
    }

    private static ApiKey CreateKey(string plaintext, ApiKeyType type) => new()
    {
        Id = Guid.NewGuid(),
        Name = "Owner lifecycle fixture",
        KeyHash = ApiKeyAuthMiddleware.HashKey(plaintext),
        Type = type,
        IsActive = true,
        CreatedAt = DateTime.UtcNow,
        Claims = [new() { ClaimType = "scope", ClaimValue = "read:power" }]
    };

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
