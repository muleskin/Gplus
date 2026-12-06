namespace Gplus.Tests;

public class AccountTests
{
    [Fact]
    public void AddedAccounts_AreFoldersNamedLikeAnAddressThatHoldALogin()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"gplus-accounts-{Guid.NewGuid():N}");
        try
        {
            void Login(string folder) { Directory.CreateDirectory(Path.Combine(dir, folder, "token")); File.WriteAllText(Path.Combine(dir, folder, "token", "x.bin"), "x"); }
            Login("zed@example.com");
            Login("Amy@Example.com");
            Directory.CreateDirectory(Path.Combine(dir, "no-login@example.com", "token")); // sign-in never finished
            Login(".pending");                                                              // sign-in in progress
            Login("not-an-address");

            var found = GmailAccount.AddedIn(dir).ToList();

            Assert.Equal(["amy@example.com", "zed@example.com"], found.Select(a => a.Name));
            Assert.All(found, a => Assert.False(a.IsPrimary));
            Assert.Equal(Path.Combine(dir, "zed@example.com", "seen.json"), found[1].Seen);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void MissingAccountsFolder_MeansNoAddedAccounts() =>
        Assert.Empty(GmailAccount.AddedIn(Path.Combine(Path.GetTempPath(), $"gplus-none-{Guid.NewGuid():N}")));

    [Fact]
    public void PrimaryKeepsTheOriginalFileLocations()
    {
        var p = GmailAccount.Primary;
        Assert.True(p.IsPrimary);
        Assert.Equal(Path.Combine(AppPaths.DataDir, "token"), p.TokenDir);
        Assert.Equal(Path.Combine(AppPaths.DataDir, "seen.json"), p.Seen);
        Assert.Equal(Path.Combine(AppPaths.DataDir, "correspondents.json"), p.Correspondents);
        Assert.EndsWith("authorize", p.AuthorizeCommand);
        Assert.EndsWith("authorize --account two@example.com", GmailAccount.Added("Two@Example.com").AuthorizeCommand);
    }
}
