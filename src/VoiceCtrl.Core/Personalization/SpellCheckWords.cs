using System.IO;
using System.Text;
using VoiceCtrl.Core.Logging;

namespace VoiceCtrl.Core.Personalization;

/// <summary>
/// The words the user already taught spell-check with "Add to dictionary" (4.1 · 22, old ticket
/// 44): Windows' own list (which Chrome and Edge mostly use now), Word's custom dictionaries, and
/// Chrome's and Edge's lists per profile. Read only, on this PC, at start-up; they become
/// Learned words (<see cref="LearnedWords.AddFromSpellCheck"/>). A missing, locked or odd file is
/// skipped without a word to the user.
/// </summary>
public static class SpellCheckWords
{
    /// <summary>A spell-check list bigger than this is not a word list someone typed into.</summary>
    private const long MaxFileBytes = 1_000_000;

    /// <summary>The list files on this PC, under the user's Roaming and Local app data folders.</summary>
    public static IEnumerable<string> Files(string roamingAppData, string localAppData)
    {
        // Windows keeps one list per language folder ("neutral", "en-US"); Word keeps CUSTOM.DIC
        // and any custom dictionaries the user added beside it.
        foreach (string file in Find(Path.Combine(roamingAppData, "Microsoft", "Spelling"), "default.dic", SearchOption.AllDirectories))
        {
            yield return file;
        }

        foreach (string file in Find(Path.Combine(roamingAppData, "Microsoft", "UProof"), "*.dic", SearchOption.TopDirectoryOnly))
        {
            yield return file;
        }

        foreach (string browser in new[] { Path.Combine("Google", "Chrome"), Path.Combine("Microsoft", "Edge") })
        {
            foreach (string file in Find(Path.Combine(localAppData, browser, "User Data"), "Custom Dictionary.txt", SearchOption.AllDirectories))
            {
                yield return file;
            }
        }
    }

    /// <summary>Every word in <paramref name="files"/>, in file order. Never throws.</summary>
    public static IReadOnlyList<string> Read(IEnumerable<string> files)
    {
        var words = new List<string>();
        foreach (string file in files)
        {
            try
            {
                if (new FileInfo(file).Length <= MaxFileBytes)
                {
                    words.AddRange(Parse(File.ReadAllBytes(file)));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                SimpleFileLogger.LogInfo($"Learned words: skipped a spell-check list ({ex.GetType().Name})");
            }
        }

        return words;
    }

    /// <summary>
    /// The words in one list. Windows and Word write UTF-16 with a byte order mark; Chrome and Edge
    /// write UTF-8 and end with a <c>checksum_v1 = …</c> line. Comment lines (<c>#LID 1033</c> in
    /// Windows' lists, <c>!</c> in older Word ones) are skipped.
    /// </summary>
    internal static IEnumerable<string> Parse(byte[] content) =>
        Decode(content)
            .Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.Length > 0
                && !line.StartsWith('#') && !line.StartsWith('!')
                && !line.StartsWith("checksum_v1", StringComparison.Ordinal));

    private static string Decode(byte[] content)
    {
        if (content.Length >= 2 && content[0] == 0xFF && content[1] == 0xFE)
        {
            return Encoding.Unicode.GetString(content, 2, content.Length - 2);
        }

        if (content.Length >= 2 && content[0] == 0xFE && content[1] == 0xFF)
        {
            return Encoding.BigEndianUnicode.GetString(content, 2, content.Length - 2);
        }

        // UTF-16 without a mark still shows itself: every other byte of plain letters is zero.
        if (content.Length >= 4 && content[1] == 0 && content[3] == 0)
        {
            return Encoding.Unicode.GetString(content);
        }

        return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetString(content).TrimStart('﻿');
    }

    private static IEnumerable<string> Find(string directory, string pattern, SearchOption option)
    {
        try
        {
            return Directory.Exists(directory)
                ? Directory.EnumerateFiles(directory, pattern, new EnumerationOptions
                {
                    RecurseSubdirectories = option == SearchOption.AllDirectories,
                    IgnoreInaccessible = true,
                    // A browser profile's list sits one folder down; nothing deeper is a profile.
                    MaxRecursionDepth = 1,
                }).ToList()
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
