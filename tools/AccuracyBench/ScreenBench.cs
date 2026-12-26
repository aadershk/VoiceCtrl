using VoiceCtrl.Core.Personalization;

namespace VoiceCtrl.Tools.AccuracyBench;

/// <summary>
/// Names from screen (4.1 · 21): how many spoken names come out right when the window shows them,
/// and what a window full of other names costs. Replays a saved raw run's text through the Dictionary
/// corrector, as the app does Offline, with each clip's names on a made-up window instead of a
/// Dictionary. No audio and no model, so it runs in a second.
/// </summary>
internal static class ScreenBench
{
    /// <summary>The window scenes: the clip's names alone, beside a crowd or an inbox, and either alone.</summary>
    private static readonly string[] Scenes = ["names", "names+crowd", "crowd", "names+inbox", "inbox"];

    /// <summary>A busy Gmail inbox as a user in the Netherlands sees it (4.1 · 64): each row's sender,
    /// subject and first words. Service names (Berichtenbox, DigiD), holidays (New Year's, Sinterklaas),
    /// shops and people; made up by hand, as a generic inbox shows them.</summary>
    private static readonly string[] Inbox =
    [
        "Berichtenbox Nieuw bericht in uw Berichtenbox U heeft een nieuw bericht ontvangen van de Belastingdienst",
        "DigiD Inloggen met de DigiD app Er is ingelogd met uw DigiD",
        "Rabobank Je rekeningoverzicht staat klaar",
        "ING Happy New Year's from ING Bekijk je jaaroverzicht",
        "Albert Heijn Je bonusaanbiedingen voor deze week",
        "Thuisbezorgd.nl Je bestelling bij Domino's Pizza is onderweg",
        "NS Reisbevestiging Amsterdam Centraal naar Utrecht Centraal",
        "PostNL Je pakket wordt vandaag bezorgd",
        "Coolblue Bedankt voor je bestelling! Morgen in huis",
        "Zalando New Year's Sale: up to 70% off",
        "Booking.com Your booking at Hotel Okura Amsterdam is confirmed",
        "Airbnb Reminder: your trip to Lisbon starts soon",
        "LinkedIn Sophie Laurent and 12 others viewed your profile",
        "GitHub [dependabot] Bump Newtonsoft.Json in /src",
        "Google Security alert for your Google Account",
        "Spotify Your 2026 Wrapped is here",
        "Netflix New on Netflix this week",
        "Uber Your Thursday evening trip with Uber",
        "Tikkie Femke heeft je een Tikkie gestuurd",
        "Funda Nieuwe woningen in Amstelveen",
        "Marktplaats Iemand reageerde op je advertentie",
        "Vattenfall Je jaarafrekening is beschikbaar",
        "Ziggo Je factuur van december",
        "KPN Storing opgelost in jouw regio",
        "DUO Wijziging in je studieschuld",
        "Gemeente Amsterdam Afspraak bevestigd: paspoort aanvragen",
        "Zilveren Kruis Je polis voor 2027",
        "Transavia Check-in for your flight HV5131 to Malaga is open",
        "KLM Your Flying Blue statement",
        "Eurostar Your journey to London St Pancras",
        "Amazon.nl Your order has shipped",
        "AliExpress Black Friday deals end tonight",
        "Vinted Je hebt een nieuw bericht",
        "Strava Kudos from Jeroen and 3 others",
        "Duolingo Keep your streak alive!",
        "Revolut Your December statement",
        "PayPal You sent a payment to Etsy",
        "Klarna Reminder: payment due Friday",
        "Canvas Assignment due: Thesis Proposal Draft",
        "Brightspace New announcement in Machine Learning",
        "Slack Notifications from Acme Workspace",
        "Notion Weekly digest for Team Wiki",
        "Calendly New event: Intro call with Tobias Schneider",
        "Microsoft Teams Missed call from Hendrik Visser",
        "Mailchimp Your campaign Kerstborrel 2026 was sent",
        "Eventbrite Tickets for Amsterdam Dance Event",
        "Ticketmaster Coldplay at Johan Cruijff ArenA",
        "Bunq Happy Holidays from Bunq",
        "Anand Krishnan Re: Thanksgiving dinner plans",
        "Lucas de Groot Sinterklaas surprise ideas",
        "Ellen Vermeulen Fwd: Koningsdag rooster",
    ];

    /// <summary>Names a crowded window shows that no clip says: people, companies, products and code,
    /// as in a chat list, an inbox or an editor's file tree. Some sound like words the clips do say.</summary>
    private static readonly string[] Crowd =
    [
        "Anouk Bakker", "Bram Visser", "Daan Smit", "Femke Mulder", "Joost Dekker", "Lieke Brouwer", "Maarten de Vries",
        "Niels Jansma", "Sanne Hoekstra", "Thijs Kuipers", "Wouter Bosman", "Yara Veenstra", "Aarav Iyer", "Ananya Krishnan",
        "Arjun Subramanian", "Deepika Chatterjee", "Ishaan Banerjee", "Kavya Menon", "Meera Pillai", "Rohan Kapoor",
        "Sanjay Natarajan", "Tanvi Deshpande", "Vikram Reddy", "Zara Qureshi", "Olumide Okafor", "Chiamaka Eze", "Tunde Bello",
        "Ngozi Nwosu", "Kwame Mensah", "Amara Diallo", "Mateusz Kowalski", "Agnieszka Nowak", "Piotr Lewandowski",
        "Zofia Kaminska", "Lukas Hoffmann", "Annika Schreiber", "Matthias Becker", "Henrike Vogel", "Giulia Rossi",
        "Lorenzo Bianchi", "Chiara Ferrari", "Matteo Romano", "Camille Moreau", "Mathieu Lefebvre", "Elodie Girard",
        "Thibault Mercier", "Ingrid Lindqvist", "Sven Johansson", "Astrid Nilsson", "Hiroshi Tanaka", "Yuki Nakamura",
        "Haruto Sato", "Mei Lin", "Jiayi Zhang", "Siobhan Murphy", "Niamh Gallagher", "Declan Byrne", "Callum McLeod",
        "Fenna Wijnberg", "Jelle Zwart", "Wessel Hendriks", "Marloes Verbeek", "Sjoerd Postma", "Hanneke Willems",
        "Koen Timmermans", "Lotte Peeters", "Pieter Claes", "Rania Haddad", "Omar Farouk", "Leila Karimi",
        "Adyen", "Philips", "Heineken", "Rabobank", "ASML", "Notion", "Figma", "Jira", "Confluence", "Miro", "Dropbox",
        "Tableau", "Looker", "Qlik", "Terraform", "Ansible", "Jenkins", "Kotlin", "TypeScript", "PostgreSQL", "Redis",
        "Kafka", "Elasticsearch", "Snowflake", "Databricks", "Datadog", "Zendesk", "HubSpot", "Salesforce", "Workday",
        "DictationController", "PasteTarget", "SpeechSplitter", "LiveCleanup", "OverlayView", "HotkeyCatalog",
        "PromptContext", "SmartCleanupGuard", "WindowsPasteTargets", "UserDataPaths",
    ];

    /// <summary>The names one clip's window shows in a scene, as the reader hands them over (nearest the
    /// box first): the clip's own names (an email's To line, a chat's name) alone, beside a crowd, or
    /// only a crowd.</summary>
    private static IReadOnlyList<string> NamesFor(TestScript script, string scene)
    {
        string own = string.Join(", ", script.Terms);
        return scene switch
        {
            "names" => Pick([own]),

            // An email to the clip's people beside an inbox of others, filling the cap.
            "names+crowd" => Pick([own, .. Crowd]),

            // None of the people said: what the names cost when they are only on screen.
            "crowd" => Pick(Crowd),
            "names+inbox" => Pick([own, .. Inbox]),
            "inbox" => Pick(Inbox),
            _ => [],
        };
    }

    public static int Run(ScriptSet set, string pipeline)
    {
        RunResult? raw = Runner.LoadRuns(set).FirstOrDefault(r => r.Pipeline == pipeline && !r.WithDictionary);
        if (raw is null)
        {
            Console.Error.WriteLine($"No saved {pipeline} run to replay. Run `run {pipeline}` first.");
            return 2;
        }

        var byId = set.Scripts.ToDictionary(s => s.Id);
        Func<string, bool> isOrdinaryWord = BuiltInVocabulary.Shared.IsOrdinaryWord;
        IReadOnlyList<DictionaryEntry> dictionary = Runner.BuildBenchDictionary(set).Dictionary;

        RunResult Corrected(string name, Func<TestScript, IReadOnlyList<DictionaryEntry>> words) => new(
            name, false, DateTime.UtcNow,
            [.. raw.Clips.Select(clip => clip with
            {
                Hypothesis = clip.Hypothesis is null ? null : DictionaryCorrector.Apply(clip.Hypothesis, words(byId[clip.Id]), isOrdinaryWord),
            })]);

        List<RunResult> runs =
        [
            Corrected(pipeline + " raw", _ => []),
            .. Scenes.Select(scene => Corrected($"{pipeline} screen:{scene}", script => Entries(NamesFor(script, scene)))),
            Corrected(pipeline + " Dictionary", _ => dictionary),
        ];

        Console.WriteLine($"Names from screen on the saved {pipeline} run ({raw.Clips.Count} clips), corrector only, no Dictionary unless named.");
        Console.WriteLine();
        Console.WriteLine(Scorer.Report(set, runs));
        Console.WriteLine();
        Console.WriteLine(NameRecall(set, runs));
        Console.WriteLine(Changes(runs[0], runs.Single(r => r.Pipeline.EndsWith("screen:crowd", StringComparison.Ordinal)), byId));
        Console.WriteLine(Changes(runs[0], runs.Single(r => r.Pipeline.EndsWith("screen:inbox", StringComparison.Ordinal)), byId));
        Console.WriteLine($"Inbox names ({Pick(Inbox).Count}): {string.Join(", ", Pick(Inbox))}");
        Console.WriteLine();
        Console.WriteLine(TextChanges(Path.Combine(set.Root, "screen-texts.txt")));
        return 0;
    }

    /// <summary>Texts said as they are, under the crowd and the inbox: every change is a swap (4.1 · 64).</summary>
    private static string TextChanges(string path)
    {
        if (!File.Exists(path))
        {
            return $"No {path} to replay.";
        }

        string[] texts = [.. File.ReadAllLines(path).Where(line => line.Length > 0 && !line.StartsWith('#'))];
        var report = new System.Text.StringBuilder($"Texts in {Path.GetFileName(path)} ({texts.Length}) the crowd or inbox changed:\n");
        int changed = 0;
        foreach ((string scene, string[] window) in new[] { ("crowd", Crowd), ("inbox", Inbox) })
        {
            IReadOnlyList<DictionaryEntry> names = Entries(Pick(window));
            foreach (string text in texts)
            {
                string after = DictionaryCorrector.Apply(text, names, BuiltInVocabulary.Shared.IsOrdinaryWord);
                if (after != text)
                {
                    changed++;
                    report.AppendLine($"  {scene}: {text}\n    after: {after}");
                }
            }
        }

        report.AppendLine(changed == 0 ? "  none" : $"  {changed} change(s)");
        return report.ToString();
    }

    private static IReadOnlyList<string> Pick(IEnumerable<string> window) => ScreenNames.Pick(null, window, BuiltInVocabulary.Shared.IsOrdinaryWord);

    private static IReadOnlyList<DictionaryEntry> Entries(IReadOnlyList<string> names) => [.. names.Select(name => new DictionaryEntry(name, []))];

    /// <summary>Recall of the terms a window would show as names (capitalised, not ordinary English):
    /// the ones this feature is for. "load factor" or "conda" never come from the screen.</summary>
    private static string NameRecall(ScriptSet set, IReadOnlyList<RunResult> runs)
    {
        var byId = set.Scripts.ToDictionary(s => s.Id);
        var report = new System.Text.StringBuilder("| Run | Name terms right | Exact case |\n|---|---|---|\n");
        foreach (RunResult run in runs)
        {
            int spoken = 0, found = 0, exact = 0;
            foreach (ClipResult clip in run.Clips)
            {
                foreach (string term in byId[clip.Id].Terms.Where(term => Pick([term]).Count > 0))
                {
                    spoken++;
                    found += TextScoring.TermFound(term, clip.Hypothesis ?? string.Empty, keepCase: false) ? 1 : 0;
                    exact += TextScoring.TermFound(term, clip.Hypothesis ?? string.Empty, keepCase: true) ? 1 : 0;
                }
            }

            report.AppendLine($"| {run.Name} | {found}/{spoken} | {exact}/{spoken} |");
        }

        return report.ToString();
    }

    /// <summary>Every clip a window of other people's names changed: each one is a word said as it
    /// was and rewritten into a name that was only on screen.</summary>
    private static string Changes(RunResult before, RunResult after, Dictionary<string, TestScript> byId)
    {
        var report = new System.Text.StringBuilder($"Clips the crowd alone changed ({after.Name}):\n");
        int changed = 0;
        foreach ((ClipResult b, ClipResult a) in before.Clips.Zip(after.Clips))
        {
            if (b.Hypothesis != a.Hypothesis)
            {
                changed++;
                report.AppendLine($"  {b.Id} ({byId[b.Id].Category})\n    before: {b.Hypothesis}\n    after:  {a.Hypothesis}");
            }
        }

        report.AppendLine(changed == 0 ? "  none" : $"  {changed} clip(s)");
        return report.ToString();
    }
}
