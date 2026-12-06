using Gplus.Filtering;
using Gplus.State;
using Microsoft.Extensions.Options;

namespace Gplus;

/// <summary>
/// Makes one <see cref="Sweeper"/> per account, all sharing the one word filter and decision log
/// (so what any account learns, every account uses).
/// </summary>
public sealed class SweeperFactory(IOptionsMonitor<GplusOptions> options, ILogger<Sweeper> logger)
{
    public WordFilter Words { get; } = WordFilter.Load(AppPaths.Words);
    public DecisionLog Decisions { get; } = new(AppPaths.LogDir, options.CurrentValue.LogRetentionDays);

    public Sweeper Create(GmailAccount account) => new(account, Words, Decisions, options, logger);
}
