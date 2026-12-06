namespace Gplus;

/// <summary>
/// One Gmail mailbox the service sweeps. Each account has its own saved login, "already judged"
/// list and correspondent list; rules, learned senders, the word filter and logs are shared.
/// The original account keeps its files where they always were (%ProgramData%\Gplus); every
/// added account lives in %ProgramData%\Gplus\accounts\&lt;address&gt;.
/// </summary>
public sealed record GmailAccount(string Name, string Folder, bool IsPrimary)
{
    public const string PrimaryName = "primary";

    public string TokenDir => Path.Combine(Folder, "token");
    public string Seen => Path.Combine(Folder, "seen.json");
    public string Correspondents => Path.Combine(Folder, "correspondents.json");

    /// <summary>The command that signs this account in again.</summary>
    public string AuthorizeCommand
    {
        get
        {
            var exe = Environment.ProcessPath ?? @"C:\Program Files\Gplus\Gplus.exe";
            return IsPrimary ? $"\"{exe}\" authorize" : $"\"{exe}\" authorize --account {Name}";
        }
    }

    public static GmailAccount Primary => new(PrimaryName, AppPaths.DataDir, IsPrimary: true);

    public static GmailAccount Added(string email) => Added(email, AppPaths.AccountsDir);

    private static GmailAccount Added(string email, string accountsDir)
    {
        var name = email.Trim().ToLowerInvariant();
        return new(name, Path.Combine(accountsDir, name), IsPrimary: false);
    }

    /// <summary>The original account, then every added account that has a saved login.</summary>
    public static List<GmailAccount> All() => [Primary, .. AddedIn(AppPaths.AccountsDir)];

    /// <summary>Added accounts: subfolders named like an address that hold a saved login
    /// (a half-finished or deleted sign-in is skipped).</summary>
    internal static IEnumerable<GmailAccount> AddedIn(string accountsDir) =>
        !Directory.Exists(accountsDir) ? [] :
        Directory.GetDirectories(accountsDir)
            .Select(Path.GetFileName)
            .Where(n => n is not null && n.Contains('@'))
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .Select(n => Added(n!, accountsDir))
            .Where(a => Directory.Exists(a.TokenDir) && Directory.EnumerateFiles(a.TokenDir, "*.bin").Any());

    /// <summary>"primary" or an added address; null when no such account exists.</summary>
    public static GmailAccount? Find(string? name) =>
        string.IsNullOrWhiteSpace(name) || name.Equals(PrimaryName, StringComparison.OrdinalIgnoreCase)
            ? Primary
            : All().FirstOrDefault(a => a.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));
}
