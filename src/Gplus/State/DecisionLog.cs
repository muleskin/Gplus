using System.Text;
using Gplus.Filtering;
using Gplus.Mail;

namespace Gplus.State;

/// <summary>
/// One tab-separated line per judged message, in logs\decisions-yyyy-MM-dd.tsv. Opens straight
/// in Excel — sort by Score to tune thresholds, or filter Action=REMOVED to audit.
/// The service and a console "scan" may append at the same time, and Excel may hold the file
/// open, so writing is shared, retried, and never allowed to fail a sweep.
/// </summary>
public sealed class DecisionLog(string folder, int retentionDays)
{
    private const string HeaderLine = "Time\tAction\tScore\tCategory\tFromName\tFromAddress\tSubject\tReasons\tMessageId\tAccount";
    private readonly Lock _gate = new();

    public void Write(string account, MailItem m, Verdict v, string action)
    {
        var day = DateTime.Now.ToString("yyyy-MM-dd");
        var line = string.Join('\t',
            DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), action, v.Score, Clean(v.Category),
            Clean(m.FromName), Clean(m.FromAddress), Clean(m.Subject), Clean(v.ReasonText), m.Id, Clean(account));
        lock (_gate)
        {
            try { Directory.CreateDirectory(folder); }
            catch (IOException) { return; }

            // Main file first; if it stays locked (open in Excel), a side file so nothing is lost.
            if (TryAppend(Path.Combine(folder, $"decisions-{day}.tsv"), line, attempts: 5)) return;
            TryAppend(Path.Combine(folder, $"decisions-{day}-while-locked.tsv"), line, attempts: 3);
        }
    }

    private static bool TryAppend(string path, string line, int attempts)
    {
        for (int i = 0; i < attempts; i++)
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                var isNew = fs.Length == 0;
                using var w = new StreamWriter(fs, new UTF8Encoding(encoderShouldEmitUTF8Identifier: isNew));
                if (isNew) w.WriteLine(HeaderLine);
                w.WriteLine(line);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (i < attempts - 1) Thread.Sleep(150 * (i + 1));
            }
        }
        return false;
    }

    public void Prune()
    {
        if (!Directory.Exists(folder)) return;
        var cutoff = DateTime.Now.AddDays(-retentionDays);
        foreach (var f in Directory.GetFiles(folder, "*.tsv").Concat(Directory.GetFiles(folder, "*.log")))
        {
            try { if (File.GetLastWriteTime(f) < cutoff) File.Delete(f); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* open elsewhere; next time */ }
        }
    }

    private static string Clean(string s) => s.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
}
