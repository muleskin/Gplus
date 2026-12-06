using Google.Apis.Auth.OAuth2.Responses;
using Gplus.Gmail;
using Microsoft.Extensions.Options;

namespace Gplus;

/// <summary>
/// The service loop: sweep every account, sleep, repeat — surviving network blips and missing auth.
/// Each account keeps its own schedule and failure backoff, so one account losing its login or
/// hitting a Google error never holds up the others. Accounts added with "Gplus authorize --add"
/// are picked up on the next pass without a restart.
/// </summary>
public sealed class Worker(SweeperFactory sweepers, IOptionsMonitor<GplusOptions> options,
    ILoggerFactory loggers, ILogger<Worker> logger) : BackgroundService
{
    private sealed class Slot(Sweeper sweeper, AuthAlert alert)
    {
        public Sweeper Sweeper { get; } = sweeper;
        public AuthAlert Alert { get; } = alert;
        public DateTime Due { get; set; } = DateTime.MinValue;
        public int Failures { get; set; }
    }

    private readonly Dictionary<string, Slot> _slots = new(StringComparer.OrdinalIgnoreCase);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var opt = options.CurrentValue;
        logger.LogInformation("Gplus started: action={Action}, dryRun={DryRun}, every {Seconds}s, query \"{Query}\", data in {Dir}",
            opt.Action, opt.DryRun, opt.PollIntervalSeconds, opt.Query, AppPaths.DataDir);

        var lastPrune = DateTime.MinValue;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                SyncAccounts();
                foreach (var slot in _slots.Values.Where(s => s.Due <= DateTime.Now).ToList())
                {
                    if (stoppingToken.IsCancellationRequested) break;
                    slot.Due = DateTime.Now + await SweepOneAsync(slot, stoppingToken);
                }

                if (DateTime.Now - lastPrune > TimeSpan.FromDays(1))
                {
                    sweepers.Decisions.Prune();
                    lastPrune = DateTime.Now;
                }

                // Wake for the next account that's due, but look for newly added accounts at least each minute.
                var next = _slots.Values.Select(s => s.Due).DefaultIfEmpty(DateTime.Now).Min() - DateTime.Now;
                var wait = TimeSpan.FromSeconds(Math.Clamp(next.TotalSeconds, 1, 60));
                try { await Task.Delay(wait, stoppingToken); }
                catch (OperationCanceledException) { break; }
            }
        }
        finally
        {
            foreach (var s in _slots.Values) s.Sweeper.Dispose();
        }
    }

    /// <summary>Starts sweeping new accounts and stops sweeping removed ones.</summary>
    private void SyncAccounts()
    {
        var current = GmailAccount.All();
        foreach (var gone in _slots.Keys.Except(current.Select(a => a.Name), StringComparer.OrdinalIgnoreCase).ToList())
        {
            logger.LogInformation("Account {Account} removed; no longer sweeping it", gone);
            _slots[gone].Sweeper.Dispose();
            _slots.Remove(gone);
        }
        foreach (var account in current.Where(a => !_slots.ContainsKey(a.Name)))
        {
            if (!account.IsPrimary) logger.LogInformation("Account {Account} added; sweeping it from now on", account.Name);
            _slots[account.Name] = new Slot(sweepers.Create(account), new AuthAlert(account, loggers.CreateLogger<AuthAlert>()));
        }
    }

    /// <summary>One sweep of one account; returns how long until its next one.</summary>
    private async Task<TimeSpan> SweepOneAsync(Slot slot, CancellationToken stoppingToken)
    {
        var opt = options.CurrentValue;
        var sweeper = slot.Sweeper;
        try
        {
            var r = await sweeper.SweepAsync(new SweepOptions(Apply: !opt.DryRun, UseSeen: true), stoppingToken);
            if (r.Examined > 0)
                logger.LogInformation("{Account}: sweep: {Listed} unread, {Examined} new examined, {Junk} junk, {Removed} removed{Dry}",
                    sweeper.Account, r.Listed, r.Examined, r.Junk, r.Removed, opt.DryRun ? " (dry run)" : "");
            if (r.Trained + r.Restored > 0)
                logger.LogInformation("{Account}: training: {Trained} learned from {Train}, {Restored} restored from {NotJunk}",
                    sweeper.Account, r.Trained, opt.TrainLabel, r.Restored, opt.NotJunkLabel);
            if (r.WordsLearned > 0)
                logger.LogInformation("Word filter: learned {New} examples; now {Spam} junk / {Ham} good, {State}",
                    r.WordsLearned, r.WordsSpam, r.WordsHam,
                    r.WordsActive ? "scoring" : $"starts scoring at {opt.WordFilterMinSpam} / {opt.WordFilterMinHam}");
            slot.Failures = 0;
            slot.Alert.LoginOk(sweeper.Account);
            return TimeSpan.FromSeconds(Math.Max(30, opt.PollIntervalSeconds));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return TimeSpan.Zero;
        }
        catch (NotAuthorizedException ex)
        {
            logger.LogError("{Account}: {Message}", sweeper.Account, ex.Message);
            slot.Alert.LoginFailed(opt, "Gplus has no saved Gmail login for this account.", sweeper.Account);
            sweeper.Reset();
            return TimeSpan.FromMinutes(5);
        }
        catch (TokenResponseException ex) when (ex.Error?.Error == "invalid_grant")
        {
            logger.LogError("{Account}: Google rejected the saved login (revoked or expired). Run: {Command}",
                sweeper.Account, sweeper.Mailbox.AuthorizeCommand);
            slot.Alert.LoginFailed(opt, "Google rejected the saved login (revoked or expired).", sweeper.Account);
            sweeper.Reset();
            return TimeSpan.FromMinutes(15);
        }
        catch (Exception ex)
        {
            // Network outage, Google 5xx, quota — back off exponentially up to 30 min.
            slot.Failures++;
            var wait = TimeSpan.FromSeconds(Math.Min(1800, 30 * Math.Pow(2, Math.Min(slot.Failures, 6))));
            logger.LogWarning(ex, "{Account}: sweep failed (attempt {Failures}); retrying in {Wait}", sweeper.Account, slot.Failures, wait);
            sweeper.Reset();
            return wait;
        }
    }
}
