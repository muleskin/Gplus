using Gplus.Filtering;
using Gplus.Mail;
using Gplus.State;

namespace Gplus.Tests;

/// <summary>
/// Regressions from a whole-inbox preview (2026-10-08) that would have trashed real mail: the word
/// filter removing mail on its own, a Gplus-Train lesson on one promo blocking a company's receipts,
/// receipt wording the transactional patterns missed, and the decisions log crashing a run.
/// </summary>
public class SafetyTests
{
    private static int _id;

    private static MailItem Mail(string from, string subject, string body = "", bool bulk = false) => new()
    {
        Id = "s" + Interlocked.Increment(ref _id),
        FromAddress = Addresses.Parse(from).Address,
        FromName = Addresses.Parse(from).Name,
        Subject = subject,
        Body = body,
        Recipients = ["perry.test@gmail.com"],
        Headers = bulk
            ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["List-Unsubscribe"] = "<mailto:u@x>" }
            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
    };

    private static RuleSet Rules() => RuleSet.Load(Path.Combine(AppContext.BaseDirectory, "rules.default.json"));

    /// <summary>A filter that has learned "regarding your account / application" is junk (loan spam).</summary>
    private static WordFilter AccountWordsAreJunk()
    {
        var f = new WordFilter();
        for (int i = 0; i < 30; i++)
        {
            f.Train(Mail($"Loans <x{i}@lend{i}.example>", "Regarding your account application",
                "Regarding your account: your application is approved, confirm your info to receive funds"), spam: true);
            f.Train(Mail($"Club <sec{i}@club{i}.example>", "Club meeting minutes",
                "The repeater will be down Saturday for antenna maintenance. Bring radios to field day."), spam: false);
        }
        return f;
    }

    // ---- word filter only tips the balance ----------------------------------------------------

    [Fact]
    public void Word_filter_alone_never_removes_mail()
    {
        var m = Mail("GitHub <noreply@github.example>", "Regarding your account", "Regarding your account application info");
        var v = new JunkClassifier(Rules()).Classify(m, new ClassifyContext { Words = AccountWordsAreJunk() });
        Assert.False(v.IsJunk, v.ReasonText);
        Assert.Equal(0, v.WordPoints);
        Assert.Contains(v.Reasons, r => r.Contains("not counted") && r.Contains("no other sign"));
    }

    [Fact]
    public void Word_filter_never_counts_against_transactional_mail()
    {
        var m = Mail("Bank <alerts@bank.example>", "Your statement is ready for your account",
            "Regarding your account application", bulk: true);
        var v = new JunkClassifier(Rules()).Classify(m, new ClassifyContext { Words = AccountWordsAreJunk() });
        Assert.False(v.IsJunk, v.ReasonText);
        Assert.Contains(v.Reasons, r => r.Contains("not counted") && r.Contains("transactional"));
    }

    [Fact]
    public void Word_filter_still_tips_mail_the_rules_find_suspicious()
    {
        var m = Mail("Loans <offers@newlender.example>", "Regarding your account application",
            "Regarding your account: confirm your info to receive funds", bulk: true); // List-Unsubscribe = 3
        var v = new JunkClassifier(Rules()).Classify(m, new ClassifyContext { Words = AccountWordsAreJunk() });
        Assert.True(v.WordPoints > 0, v.ReasonText);
        Assert.True(v.IsJunk, v.ReasonText);
    }

    // ---- learned blocks give way to receipts --------------------------------------------------

    private static JunkClassifier WithLearnedBlock(string sender)
    {
        var learned = new LearnedRules();
        learned.AddBlock(sender, "promo");
        var rules = Rules();
        learned.MergeInto(rules);
        return new JunkClassifier(rules);
    }

    [Theory]
    [InlineData("Uber <noreply@uber.com>", "Your Thursday afternoon trip with Uber")]
    [InlineData("Uber <no-reply@uber.com>", "Reservation confirmed for Tuesday, May 5")]
    [InlineData("Groupon <orders@r.groupon.com>", "Purchase Confirmed: Thank you for your purchase!")]
    public void Receipt_from_a_trained_away_company_survives(string from, string subject)
    {
        var domain = Addresses.DomainOf(Addresses.Parse(from).Address);
        var v = WithLearnedBlock(domain).Classify(Mail(from, subject, bulk: true));
        Assert.False(v.IsJunk, v.ReasonText);
    }

    [Fact]
    public void Promotions_from_a_trained_away_company_are_still_removed()
    {
        var v = WithLearnedBlock("uber.com").Classify(Mail("Uber <noreply@uber.com>", "You can still save up to $25 off your next order"));
        Assert.True(v.IsJunk, v.ReasonText);
        Assert.Contains(v.Reasons, r => r.Contains("learned block"));
    }

    [Fact]
    public void Hand_written_block_list_stays_absolute()
    {
        var v = new JunkClassifier(Rules()).Classify(Mail("Temu <orders@temu.com>", "Your order #12345 has shipped"));
        Assert.True(v.IsJunk);
        Assert.Equal("Blocked", v.Category);
    }

    // ---- receipt wording seen in a real inbox -------------------------------------------------

    [Theory]
    [InlineData("Reservation confirmed for Friday, August 28")]
    [InlineData("Your Thursday afternoon trip with Uber")]
    [InlineData("Reservation Confirmation #77483255 for Sheraton Austin Georgetown")]
    [InlineData("Costco Travel: Booking #C489687454")]
    [InlineData("Purchase Confirmed: Thank you for your purchase!")]
    [InlineData("026181 is your Paperclip code")]
    [InlineData("Fish Audio: Confirm it's you")]
    [InlineData("Ted Lobkowicz paid you $600.00")]
    [InlineData("Paula Epps commented on a payment between you and Paula Epps")]
    [InlineData("Shopify Balance statements are ready")]
    [InlineData("Heads up! Your AT&T account still has a balance due.")]
    [InlineData("[GitHub] A personal access token (classic) has been added to your account")]
    [InlineData("Your vehicle registration expires soon")]
    [InlineData("Your Google data is ready to download")]
    [InlineData("Payment for your Trade Assurance order 318014310001")]
    [InlineData("[#XN777389] Message from AUGUSTA VILLAGE TOWNHOMES MAINT.")]
    [InlineData("Your available account balance is low")]
    [InlineData("Appointment Scheduled: Group 1 Toyota Southwest Houston")]
    [InlineData("Your Reliant electricity bill (Due 09/01/2022) is ready to view.")]
    [InlineData("Bill Pay Confirmation")]
    [InlineData("Kirkland's Smoky Mountain Cabins has replied to your message")]
    [InlineData("Your gift card was sent to Rebecca Dugat!")]
    [InlineData("John Dugat sent you a gift")]
    [InlineData("Clare V. Order CV380790 Confirmed")]
    [InlineData("Invoice 237790")]
    [InlineData("Order details for 236208")]
    [InlineData("Orbitz travel confirmation - Oct 18 - (Itinerary # 72893728073051)")]
    [InlineData("Confirmation: Sunrise Grand Teton Wildlife Tour on Wednesday")]
    [InlineData("Your package is on the way!")]
    [InlineData("You order has arrived!")]
    [InlineData("Your BATCH order arrives today!")]
    [InlineData("Cologuard kit has arrived")]
    [InlineData("Your Item(s) Are Ready for Pick Up at Lowe's of Cinco Ranch")]
    [InlineData("Shipment notification #89748851")]
    [InlineData("Your ROSENBERG Sherwin Williams Store order has been canceled.")]
    [InlineData("Medical Records for Rosy Dugat from Emergency Animal Hospital")]
    [InlineData("Claim Notification")]
    [InlineData("An important message about your recent Rx, John.")]
    [InlineData("Let's Encrypt certificate expiration notice for domain \"example.com\"")]
    [InlineData("Confirmation of Payment - AUGUSTA VILLAGE TOWNHOMES MAINTENANCE")]
    [InlineData("Reminder: Renew Your Boat Registration")]
    [InlineData("Your test results are available")]
    [InlineData("Estimate from Emergency - GCVS (95882)")]
    public void Real_receipts_and_account_mail_count_as_transactional(string subject)
    {
        var v = new JunkClassifier(Rules()).Classify(Mail("Service <no-reply@service.example>", subject));
        Assert.Contains(v.Reasons, r => r.Contains("transactional"));
    }

    [Theory]
    [InlineData("Get $5 off your Amazon.com order")]
    [InlineData("Save 20% on your next order")]
    [InlineData("Get $10 off your first order")]
    [InlineData("Activate your ESPN Unlimited subscription now!")]
    [InlineData("Get a $25 gift card when you spend $100")]
    [InlineData("Renew today and save 50% on your subscription")]
    [InlineData("Your exclusive offer awaits - act now!")]
    public void Promotions_dressed_as_receipts_are_not_transactional(string subject)
    {
        var v = new JunkClassifier(Rules()).Classify(Mail("Shop <deals@e.shop.example>", subject, bulk: true));
        Assert.DoesNotContain(v.Reasons, r => r.Contains("transactional"));
    }

    [Fact]
    public void An_important_notice_is_not_a_scam_phrase()
    {
        var v = new JunkClassifier(Rules()).Classify(Mail("ENT & Allergy <no.reply@entandallergy.example>", "Important Notice"));
        Assert.DoesNotContain(v.Reasons, r => r.Contains("Scams"));
    }

    // ---- balanced word-filter examples --------------------------------------------------------

    [Fact]
    public void One_sender_cannot_dominate_the_examples()
    {
        var f = new WordFilter();
        for (int i = 0; i < 25; i++)
        {
            var order = Mail("Amazon.com <shipment-tracking@amazon.com>", $"Your order {i} shipped", "your orders");
            Assert.True(f.HasRoomFor(order, spam: false, maxPerSender: 25));
            f.Train(order, spam: false);
        }
        var next = Mail("Amazon.com <auto-confirm@amazon.com>", "Your order 26 shipped", "your orders");
        Assert.False(f.HasRoomFor(next, spam: false, maxPerSender: 25)); // same registrable domain
        Assert.True(f.HasRoomFor(next, spam: true, maxPerSender: 25));   // the other side is separate
        Assert.True(f.HasRoomFor(Mail("Bank <a@bank.example>", "Statement", ""), spam: false, maxPerSender: 25));
    }

    [Fact]
    public void Retraining_moves_the_sender_count_too()
    {
        var f = new WordFilter();
        var m = Mail("Shop <news@shop.example>", "Sale", "big sale");
        f.Train(m, spam: true);
        f.Train(m, spam: false);
        Assert.Equal(0, f.SenderCount(m, spam: true));
        Assert.Equal(1, f.SenderCount(m, spam: false));
    }

    [Fact]
    public void Skipped_messages_are_remembered_but_not_counted()
    {
        var f = new WordFilter();
        var m = Mail("Shop <news@shop.example>", "Sale", "big sale");
        f.MarkSkipped(m.Id);
        Assert.Equal("x", f.TrainedAs(m.Id));
        Assert.Equal((0, 0), (f.SpamCount, f.HamCount));
        Assert.True(f.Train(m, spam: true)); // a training label still teaches it
        Assert.Equal((1, 0), (f.SpamCount, f.HamCount));
    }

    [Fact]
    public void An_old_unbalanced_word_list_starts_over()
    {
        var path = Path.Combine(Path.GetTempPath(), $"gplus-words-v1-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, """{ "Spam": 1471, "Ham": 5005, "Tokens": { "amazon": [0, 4239] }, "Trained": {} }""");
            var f = WordFilter.Load(path);
            Assert.True(f.WasReset);
            Assert.Equal((0, 0, 0), (f.SpamCount, f.HamCount, f.TokenCount));

            f.Save(path);
            Assert.False(WordFilter.Load(path).WasReset); // the new file is current
        }
        finally { File.Delete(path); }
    }

    // ---- the decisions log can't crash a run ---------------------------------------------------

    [Fact]
    public void Decisions_log_is_shared_and_survives_a_locked_file()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"gplus-log-{Guid.NewGuid():N}");
        try
        {
            var log = new DecisionLog(dir, 60);
            var m = Mail("a@b.example", "hello");
            var v = new Verdict(false, 0, "", "test", ["test"]);
            log.Write("me@example.com", m, v, "KEPT");
            var main = Directory.GetFiles(dir, "decisions-*.tsv").Single();

            // Another writer (the service vs a console scan) holding it open, shared: still appends.
            using (new FileStream(main, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                log.Write("me@example.com", m, v, "KEPT");
            Assert.Equal(3, File.ReadAllLines(main).Length); // header + 2

            // Excel-style exclusive lock: no exception, and the line lands in a side file.
            using (new FileStream(main, FileMode.Open, FileAccess.Read, FileShare.Read))
                log.Write("me@example.com", m, v, "KEPT");
            var side = Directory.GetFiles(dir, "*-while-locked.tsv").Single();
            Assert.Equal(2, File.ReadAllLines(side).Length);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
