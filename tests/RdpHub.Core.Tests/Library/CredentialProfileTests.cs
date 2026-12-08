using RdpHub.Core.Library;
using RdpHub.Core.Models;
using RdpHub.Core.Storage;

namespace RdpHub.Core.Tests.Library;

public sealed class CredentialProfileTests
{
    private static readonly CredentialProfile DomainAdmin = new(Guid.Parse("c4ed0000-0000-4000-8000-000000000001"), "Domain admin", @"AD\pat.admin");
    private static readonly CredentialProfile LabLocal = new(Guid.Parse("c4ed0000-0000-4000-8000-000000000002"), "Lab local admin", "administrator");

    private static HubData Sample()
    {
        var group = new Group(Guid.Parse("0b6c0000-0000-4000-8000-000000000001"), "Servers");
        return HubData.Empty.WithGroup(group).WithProfile(DomainAdmin).WithProfile(LabLocal)
            .WithConnection(new Connection { Host = "dc01", GroupId = group.Id, CredentialProfileId = DomainAdmin.Id })
            .WithConnection(new Connection { Host = "dc02", CredentialProfileId = DomainAdmin.Id })
            .WithConnection(new Connection { Host = "lab01", CredentialProfileId = LabLocal.Id })
            .WithConnection(new Connection { Host = "web01" });
    }

    [Fact]
    public void Create_TrimsTheNameAndUserName()
    {
        var profile = CredentialProfile.Create("  Domain admin ", @" AD\me ");

        Assert.Equal("Domain admin", profile.Name);
        Assert.Equal(@"AD\me", profile.UserName);
        Assert.NotEqual(Guid.Empty, profile.Id);
    }

    [Fact]
    public void WithProfile_AddsANewProfile_AndReplacesAnExistingOneInPlace()
    {
        var renamed = DomainAdmin with { Name = "Domain admins" };

        var data = Sample().WithProfile(renamed);

        Assert.Equal(new[] { "Domain admins", "Lab local admin" }, data.CredentialProfiles.Select(p => p.Name));
        Assert.Equal("Domain admin", Sample().FindProfile(DomainAdmin.Id)!.Name); // The original is untouched.
    }

    [Fact]
    public void WithoutProfile_RemovesItAndUnlinksOnlyThePcsThatUsedIt()
    {
        var data = Sample().WithoutProfile(DomainAdmin.Id);

        Assert.Equal(new[] { LabLocal }, data.CredentialProfiles);
        Assert.Null(data.Connections.Single(c => c.Host == "dc01").CredentialProfileId);
        Assert.Null(data.Connections.Single(c => c.Host == "dc02").CredentialProfileId);
        Assert.Equal(LabLocal.Id, data.Connections.Single(c => c.Host == "lab01").CredentialProfileId);
        Assert.Equal(4, data.Connections.Count);
    }

    [Fact]
    public void ConnectionsUsing_ListsThePcsLinkedToAProfile()
    {
        Assert.Equal(new[] { "dc01", "dc02" }, Sample().ConnectionsUsing(DomainAdmin.Id).Select(c => c.Host));
        Assert.Empty(Sample().ConnectionsUsing(Guid.NewGuid()));
    }

    [Fact]
    public void FindProfile_ReturnsNullForNoIdOrAMissingProfile()
    {
        Assert.Null(Sample().FindProfile(null));
        Assert.Null(Sample().FindProfile(Guid.NewGuid()));
        Assert.Equal(LabLocal, Sample().FindProfile(LabLocal.Id));
    }

    [Fact]
    public void GroupAndConnectionChanges_KeepTheProfiles()
    {
        var group = Sample().Groups[0];

        var data = Sample().WithoutGroup(group.Id).WithoutConnection(Sample().Connections[3].Id).WithGroup(Group.Create("Lab"));

        Assert.Equal(2, data.CredentialProfiles.Count);
        Assert.Equal(DomainAdmin.Id, data.Connections.Single(c => c.Host == "dc01").CredentialProfileId);
    }

    [Fact]
    public void Library_RoundTripsProfilesThroughTheLibraryFile()
    {
        var store = TempStore();
        try
        {
            store.Save(Sample());

            var loaded = store.Load().Normalize();

            Assert.Equal(Sample().CredentialProfiles, loaded.CredentialProfiles);
            Assert.Equal(DomainAdmin.Id, loaded.Connections.Single(c => c.Host == "dc01").CredentialProfileId);
        }
        finally
        {
            File.Delete(store.FilePath);
        }
    }

    [Theory]
    [InlineData("""{ "groups": [], "connections": [ { "host": "srv" } ] }""")]
    [InlineData("""{ "groups": [], "connections": [ { "host": "srv" } ], "credentialProfiles": [ null ] }""")]
    [InlineData("""{ "groups": [], "connections": [ { "host": "srv" } ], "credentialProfiles": null }""")]
    public void Normalize_FillsInAMissingProfileListAndDropsNulls(string library)
    {
        var store = TempStore();
        try
        {
            File.WriteAllText(store.FilePath, library);

            var loaded = store.Load().Normalize();

            Assert.Empty(loaded.CredentialProfiles);
            Assert.Null(loaded.Connections[0].CredentialProfileId);
        }
        finally
        {
            File.Delete(store.FilePath);
        }
    }

    [Fact]
    public void Normalize_FillsInAProfilesMissingNameAndUserName()
    {
        var store = TempStore();
        try
        {
            File.WriteAllText(store.FilePath, """{ "groups": [], "connections": [], "credentialProfiles": [ { "id": "5d1e7a3c-0000-4000-8000-000000000009", "smartCardOnly": true } ] }""");

            var profile = Assert.Single(store.Load().Normalize().CredentialProfiles);

            Assert.Equal("", profile.Name);
            Assert.Equal("", profile.UserName);
            Assert.True(profile.SmartCardOnly);
        }
        finally
        {
            File.Delete(store.FilePath);
        }
    }

    private static JsonFileStore<HubData> TempStore() =>
        new(Path.Combine(Path.GetTempPath(), $"rdphub-profiles-{Guid.NewGuid():N}.json"), () => HubData.Empty);

    [Fact]
    public void Backup_LeavesOutProfilesAndWhichPcsUseThem()
    {
        var json = LibraryBackup.Create(Sample(), DateTimeOffset.UnixEpoch);
        var restored = LibraryBackup.Read(json);

        Assert.DoesNotContain("pat.admin", json);
        Assert.DoesNotContain("Lab local admin", json);
        Assert.DoesNotContain(DomainAdmin.Id.ToString(), json);
        Assert.Empty(restored.CredentialProfiles);
        Assert.All(restored.Connections, c => Assert.Null(c.CredentialProfileId));
    }

    [Fact]
    public void Validate_AcceptsANewProfile()
    {
        Assert.Null(CredentialProfileRules.Validate("Web admins", @"AD\web", hasPassword: true, Sample().CredentialProfiles, originalId: null));
    }

    [Theory]
    [InlineData("", "user", true, "Give the profile a name.")]
    [InlineData("   ", "user", true, "Give the profile a name.")]
    [InlineData("Name", " ", true, "Enter a user name.")]
    [InlineData("Name", "user", false, "Enter the password.")]
    [InlineData("domain ADMIN", "user", true, "You already have a profile called “Domain admin”.")]
    public void Validate_RejectsMissingFieldsAndDuplicateNames(string name, string user, bool hasPassword, string expected)
    {
        Assert.Equal(expected, CredentialProfileRules.Validate(name, user, hasPassword, Sample().CredentialProfiles, originalId: null));
    }

    [Fact]
    public void Validate_RejectsOverlongNames()
    {
        var longName = new string('a', CredentialProfileRules.MaxNameLength + 1);
        var longUser = new string('u', CredentialProfileRules.MaxUserNameLength + 1);

        Assert.NotNull(CredentialProfileRules.Validate(longName, "user", true, Array.Empty<CredentialProfile>(), null));
        Assert.NotNull(CredentialProfileRules.Validate("Name", longUser, true, Array.Empty<CredentialProfile>(), null));
    }

    [Fact]
    public void Validate_SmartCardOnlyProfile_NeedsNoPasswordOrUserName_ButStillAUniqueName()
    {
        var profiles = Sample().CredentialProfiles;

        Assert.Null(CredentialProfileRules.Validate("YubiKey", "", hasPassword: false, profiles, originalId: null, smartCardOnly: true));
        Assert.Equal("Give the profile a name.", CredentialProfileRules.Validate(" ", "", false, profiles, null, smartCardOnly: true));
        Assert.Equal("You already have a profile called “Domain admin”.",
            CredentialProfileRules.Validate("domain admin", "", false, profiles, null, smartCardOnly: true));
    }

    [Fact]
    public void SmartCardOnly_RoundTripsThroughTheLibraryFile_AndOlderProfilesArePasswordOnes()
    {
        var card = CredentialProfile.Create("YubiKey", "") with { SmartCardOnly = true };
        var store = TempStore();
        try
        {
            store.Save(Sample().WithProfile(card));

            var loaded = store.Load().Normalize();

            Assert.True(loaded.FindProfile(card.Id)!.SmartCardOnly);
            Assert.False(loaded.FindProfile(DomainAdmin.Id)!.SmartCardOnly);
            File.WriteAllText(store.FilePath, $$"""{ "groups": [], "connections": [], "credentialProfiles": [ { "id": "{{DomainAdmin.Id}}", "name": "Old", "userName": "u" } ] }""");
            Assert.False(Assert.Single(store.Load().Normalize().CredentialProfiles).SmartCardOnly);
        }
        finally
        {
            File.Delete(store.FilePath);
        }
    }

    [Fact]
    public void Validate_LetsAProfileKeepOrRecaseItsOwnName()
    {
        Assert.Null(CredentialProfileRules.Validate("DOMAIN ADMIN", @"AD\pat.admin", true, Sample().CredentialProfiles, DomainAdmin.Id));
        Assert.NotNull(CredentialProfileRules.Validate("Lab local admin", "x", true, Sample().CredentialProfiles, DomainAdmin.Id));
    }

    [Fact]
    public void NameFor_UsesTheUserNameAndNumbersItWhenTaken()
    {
        var profiles = Sample().CredentialProfiles.Append(CredentialProfile.Create(@"AD\web", @"AD\web")).ToArray();

        Assert.Equal(@"AD\sql", CredentialProfileRules.NameFor(@" AD\sql ", profiles));
        Assert.Equal(@"ad\WEB (2)", CredentialProfileRules.NameFor(@"ad\WEB", profiles));
        Assert.Equal(@"AD\web (3)", CredentialProfileRules.NameFor(@"AD\web", profiles.Append(CredentialProfile.Create(@"AD\web (2)", "x")).ToArray()));
    }

    [Fact]
    public void NameFor_StaysValidForAVeryLongUserName()
    {
        var name = CredentialProfileRules.NameFor(new string('u', CredentialProfileRules.MaxUserNameLength), Array.Empty<CredentialProfile>());

        Assert.Null(CredentialProfileRules.Validate(name, "user", hasPassword: true, Array.Empty<CredentialProfile>(), originalId: null));
    }

    [Fact]
    public void FindAccount_MatchesAPasswordProfileByUserNameIgnoringCase()
    {
        var card = new CredentialProfile(Guid.NewGuid(), "YubiKey", @"AD\card.user") { SmartCardOnly = true };
        var profiles = Sample().CredentialProfiles.Append(card).ToArray();

        Assert.Equal(DomainAdmin, CredentialProfileRules.FindAccount(@" ad\PAT.ADMIN ", profiles));
        Assert.Null(CredentialProfileRules.FindAccount(@"AD\card.user", profiles));
        Assert.Null(CredentialProfileRules.FindAccount(@"AD\nobody", profiles));
    }
}
