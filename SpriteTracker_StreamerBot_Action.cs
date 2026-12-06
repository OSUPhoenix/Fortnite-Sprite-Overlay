using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Newtonsoft.Json;
using OSWTools;
using OSWTools.Data;
using OSWTools.Theme;

public class CPHInline
{
    public bool Execute()
    {
        OpenHuntSettings();
        return true;
    }

    public bool SyncCatalog()
    {
        var sync = new SpriteCatalogSync();
        bool ok = sync.SyncFromGitHub(out var message);
        CPH.LogInfo($"[SpriteTracker] {message}");
        CPH.ShowToastNotification("Sprite Tracker", message);
        //    OverlayHttpServer.EnsureStarted(OSWData.GetDataFolder("FSprite"), out var serverMessage);
        //   CPH.LogInfo($"[SpriteTracker] {serverMessage}");
        BroadcastHuntState();
        return ok;
    }

    public bool ForceResyncCatalog()
    {
        var sync = new SpriteCatalogSync();
        sync.ClearSyncState();
        bool ok = sync.SyncFromGitHub(out var message);
        CPH.LogInfo($"[SpriteTracker] Force resync: {message}");
        CPH.ShowToastNotification("Sprite Tracker", $"Force resync: {message}");
        BroadcastHuntState();
        return ok;
    }

    public bool ImportCatalog()
    {
        var importer = new SpriteCatalogImporter();
        bool ok = importer.ImportFromCsv(out var message);
        CPH.LogInfo($"[SpriteTracker] {message}");
        CPH.ShowToastNotification("Sprite Tracker", message);
        BroadcastHuntState();
        return ok;
    }

    // ================================================================
    // SETTINGS 
    // ================================================================
    public bool OpenHuntSettings()
    {
        DpiHelper.EnsureDpiAware();
        var store = new SpriteTrackerStore();
        var catalog = store.GetCatalogSnapshot();
        var settings = store.GetHuntSettings();
        DialogResult dlg = DialogResult.Cancel;
        CatalogData resultCatalog = null;
        HuntSettings resultSettings = null;
        var t = new Thread(() =>
        {
            try
            {
                using (var f = new SpriteHuntSettingsForm(catalog, settings))
                {
                    dlg = f.ShowDialog();
                    if (dlg == DialogResult.OK)
                    {
                        resultCatalog = f.ResultCatalog;
                        resultSettings = f.ResultSettings;
                    }
                }
            }
            catch (Exception ex)
            {
                CPH.LogError($"[SpriteTracker] Settings form failed: {ex}");
                dlg = DialogResult.Cancel;
            }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (dlg != DialogResult.OK)
            return false;
        store.ReplaceCatalog(resultCatalog);
        store.SaveHuntSettings(resultSettings);
        BroadcastHuntState();
        CPH.ShowToastNotification("Sprite Tracker", "Settings saved.");
        return true;
    }

    // ================================================================
    // STREAMER COMMANDS
    // ================================================================
    public bool MarkFound()
    {
        if (!TryReadSpriteAndVariant(out var sprite, out var variant, out var usage))
        {
            SendMessage(usage);
            return false;
        }

        var store = new SpriteTrackerStore();
        bool ok = store.MarkFound(sprite, variant, out var message);
        SendMessage(message);
        if (ok)
            BroadcastHuntState();
        return ok;
    }

    public bool MarkMastered()
    {
        if (!TryReadSpriteAndVariant(out var sprite, out var variant, out var usage))
        {
            SendMessage(usage);
            return false;
        }

        var store = new SpriteTrackerStore();
        bool ok = store.MarkMastered(sprite, variant, out var message);
        SendMessage(message);
        if (ok)
            BroadcastHuntState();
        return ok;
    }

    public bool MarkNotFound()
    {
        if (!TryReadSpriteAndVariant(out var sprite, out var variant, out var usage))
        {
            SendMessage(usage);
            return false;
        }

        var store = new SpriteTrackerStore();
        bool ok = store.MarkNotFound(sprite, variant, out var message);
        SendMessage(message);
        if (ok)
            BroadcastHuntState();
        return ok;
    }

    public bool PinHunt()
    {
        if (!TryReadSpriteAndVariant(out var sprite, out var variant, out var usage))
        {
            SendMessage(usage);
            return false;
        }

        var store = new SpriteTrackerStore();
        bool ok = store.PinHunt(sprite, variant, out var message);
        SendMessage(message);
        if (ok)
            BroadcastHuntState();
        return ok;
    }

    public bool ClearHuntPin()
    {
        var store = new SpriteTrackerStore();
        store.ClearPin();
        SendMessage("Hunt overlay back to rotating automatically.");
        BroadcastHuntState();
        return true;
    }

    public bool SetGoalToMaster()
    {
        var store = new SpriteTrackerStore();
        var settings = store.GetHuntSettings();
        settings.HuntGoal = "master";
        store.SaveHuntSettings(settings);
        CPH.SendMessage("Hunt overlay now rotating through sprites you're working to master.");
        BroadcastHuntState();
        return true;
    }

    public bool SetGoalToFind()
    {
        var store = new SpriteTrackerStore();
        var settings = store.GetHuntSettings();
        settings.HuntGoal = "find";
        store.SaveHuntSettings(settings);
        CPH.SendMessage("Hunt overlay back to rotating through sprites you haven't found yet.");
        BroadcastHuntState();
        return true;
    }

    // ================================================================
    // VIEWER COMMAND 
    // ================================================================
    public bool QuerySprite()
    {
        CPH.TryGetArg("rawInput", out string rawInput);
        rawInput = (rawInput ?? "").Trim();
        if (string.IsNullOrWhiteSpace(rawInput))
        {
            SendMessage("Usage: !sprite <name> — or !sprite <name>, <variant> for an exact match.");
            return false;
        }

        var store = new SpriteTrackerStore();
        // includeUnfound: true — the overlay's query display shows
        // not-yet-found variants too (greyed out), not just owned
        // ones, so this needs the full set either way.
        List<SpriteMatch> allResults = TrySplitTwoParts(rawInput, out var part1, out var part2) ? store.Query(part1, part2, includeUnfound: true) : store.QueryFreeText(rawInput, includeUnfound: true);
        SendMessage(FormatQueryChatMessage(allResults, rawInput));
        BroadcastQueryResult(rawInput, allResults);
        return true;
    }

    // ================================================================
    // OVERLAY STATE 
    // ================================================================
    public bool RefreshHuntState()
    {
        BroadcastHuntState();
        return true;
    }

    // Pushes current hunt list / pin / stats to sprite-hunt-overlay.html
    private void BroadcastHuntState()
    {
        var store = new SpriteTrackerStore();
        var stats = store.GetStats();
        var payload = new Dictionary<string, object>
        {
            ["event"] = "SpriteTracker",
            ["command"] = "state",
            ["huntList"] = store.GetHuntList(),
            ["pinned"] = store.GetPinnedHunt(),
            ["huntGoal"] = store.GetHuntGoal(),
            ["stat"] = new Dictionary<string, object>
            {
                ["collected"] = stats.Collected,
                ["total"] = stats.Total
            }
        };
        CPH.WebsocketBroadcastJson(JsonConvert.SerializeObject(payload, CamelCaseSettings));
    }

    // Pushes a !sprite query's results (found+not-found both included)
    // to sprite-hunt-overlay.html's query display — full-color for
    // owned variants, greyed for not-yet-found ones. Separate broadcast
    // from BroadcastHuntState (different "command" value) since this
    // is triggered per-query, not per-mutation, and the overlay's query
    // panel is an independent element from the main hunt panel.
    private void BroadcastQueryResult(string queryText, List<SpriteMatch> results)
    {
        var payload = new Dictionary<string, object>
        {
            ["event"] = "SpriteTracker",
            ["command"] = "query",
            ["queryText"] = queryText,
            ["results"] = results
        };
        CPH.WebsocketBroadcastJson(JsonConvert.SerializeObject(payload, CamelCaseSettings));
    }

    // SpriteMatch/CatalogData use normal PascalCase C# property names
    // this converts them to camelCase
    private static readonly JsonSerializerSettings CamelCaseSettings = new JsonSerializerSettings
    {
        ContractResolver = new Newtonsoft.Json.Serialization.CamelCasePropertyNamesContractResolver()
    };
    // ================================================================
    // SHARED HELPERS 
    // ================================================================
    private bool TryReadSpriteAndVariant(out string sprite, out string variant, out string usageMessage)
    {
        CPH.TryGetArg("rawInput", out string rawInput);
        usageMessage = "Usage: <sprite name>, <variant> — e.g. \"Zero Point, Cube\".";
        return TrySplitTwoParts(rawInput, out sprite, out variant);
    }

    private bool TrySplitTwoParts(string rawInput, out string part1, out string part2)
    {
        part1 = null;
        part2 = null;
        if (string.IsNullOrWhiteSpace(rawInput))
            return false;
        int idx = rawInput.IndexOf(',');
        if (idx < 0)
            return false;
        part1 = rawInput.Substring(0, idx).Trim();
        part2 = rawInput.Substring(idx + 1).Trim();
        return !string.IsNullOrWhiteSpace(part1) && !string.IsNullOrWhiteSpace(part2);
    }

    private const int MaxResultsShown = 10;
    private string FormatQueryChatMessage(List<SpriteMatch> allResults, string queryText)
    {
        if (allResults.Count == 0)
            return $"No matches found for \"{queryText}\".";
        var owned = allResults.Where(m => m.State != "not-found").ToList();
        if (owned.Count == 0)
            return $"Haven't found or mastered any \"{queryText}\" sprites yet — {allResults.Count} to hunt for!";
        var shown = owned.Take(MaxResultsShown).Select(m => $"{m.SpriteName} ({m.VariantName}): {m.State}");
        var line = string.Join("; ", shown);
        if (owned.Count > MaxResultsShown)
            line += $"; +{owned.Count - MaxResultsShown} more";
        return line;
    }

    private void SendMessage(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return;
        var lib = new OSWLib(CPH, "Chat");
        CPH.TryGetArg<string>("commandSource", out string platform);
        {
            if (platform == "twitch")
                lib.SendTwitchMessage(message);
            if (platform == "youtube")
                lib.SendYouTubeMessage(message);
            if (platform == "kick")
                lib.SendKickMessage(message);
        }
    }
}

internal static class CsvUtil
{
    public static IEnumerable<Dictionary<string, string>> ReadCsvFile(string path)
    {
        using (var reader = new StreamReader(path, Encoding.UTF8))
        {
            foreach (var row in ReadCsvReader(reader))
                yield return row;
        }
    }

    public static IEnumerable<Dictionary<string, string>> ReadCsvText(string csvText)
    {
        using (var reader = new StringReader(csvText ?? ""))
        {
            foreach (var row in ReadCsvReader(reader))
                yield return row;
        }
    }

    private static IEnumerable<Dictionary<string, string>> ReadCsvReader(TextReader reader)
    {
        string headerLine = reader.ReadLine();
        if (headerLine == null)
            yield break;
        var headers = ParseLine(headerLine);
        string line;
        while ((line = reader.ReadLine()) != null)
        {
            if (line.Length == 0)
                continue;
            var fields = ParseLine(line);
            var row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < headers.Count; i++)
                row[headers[i]] = i < fields.Count ? fields[i] : "";
            yield return row;
        }
    }

    // Minimal RFC-4180-style CSV line parser: tracks quote state so
    // a comma or quote inside a quoted field doesn't split the field,
    // and "" inside quotes is an escaped literal quote.
    public static List<string> ParseLine(string line)
    {
        var fields = new List<string>();
        var current = new StringBuilder();
        bool inQuotes = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < line.Length && line[i + 1] == '"')
                    {
                        current.Append('"');
                        i++;
                    }
                    else
                        inQuotes = false;
                }
                else
                {
                    current.Append(c);
                }
            }
            else
            {
                if (c == '"')
                    inQuotes = true;
                else if (c == ',')
                {
                    fields.Add(current.ToString());
                    current.Clear();
                }
                else
                    current.Append(c);
            }
        }

        fields.Add(current.ToString());
        return fields;
    }

    public static string GetField(Dictionary<string, string> row, string key) => row.TryGetValue(key, out var v) ? v : "";
    public static bool IsYes(string value) => string.Equals((value ?? "").Trim(), "yes", StringComparison.OrdinalIgnoreCase);
}

internal static class SpriteCatalogRules
{
    // Variant display name -> filename code used in the sprite image repo.
    //
    // CHANGED: this table is now only for variants whose filename code
    // does NOT match the display name ("Base" -> basic, "Cheat Master"
    // -> cheat, ...). Any variant NOT listed here gets its code derived
    // automatically by VariantSuffix() below — "Infinite" -> infinite,
    // "Out of Time" -> outoftime — so a new variant name no longer
    // needs a code change as long as the image is named
    // {sprite}_{variant-with-no-spaces}.png.
    public static readonly Dictionary<string, string> VariantToSuffix =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        { "Base", "basic" },
        { "Gold", "gold" },
        { "Gummy", "gummy" },
        { "Galaxy", "galaxy" },
        { "Holofoil", "holofoil" },
        { "Cube", "cube" },
        { "Gem", "gem" },
        { "Quack", "quack" },
        { "Cheat Master", "cheat" },
        { "Loot Hacker", "hacker" },
        // Assumption: only the CSV's display text was renamed from
        // "Bounty" to "Bounty Hunter" — the image files themselves
        // are assumed to still be named *_bounty.png. If the repo's
        // images were also renamed, this suffix needs updating too.
        { "Bounty Hunter", "bounty" },
        { "Trick or Treat", "trick" },
        // New with the "Treasure Hunters" season.
        { "Fortune", "fortune" },
        { "Cursed", "cursed" },
    };

    // Known renames in the master catalog's own variant naming —
    // old display name -> new display name. Used by
    // SpriteTrackerStore.MergeMasterRows to carry a sprite's
    // tracked State across a rename instead of either losing it
    // (if the old name just got pruned as stale) or resetting it
    // to "not-found" under the new name (which is what happens by
    // default, since a new name looks like a brand-new variant
    // with no history). Add an entry here whenever the master
    // catalog's own variant naming changes, so anyone who already
    // had progress under the old name doesn't lose it.
    public static readonly Dictionary<string, string> VariantRenames =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        { "Bounty Hunter", "Bounty" },
    };

    // Sprite names whose auto-generated slug doesn't match the
    // repo's actual filenames. Add to this as new mismatches turn up.
    public static readonly Dictionary<string, string> SpriteSlugOverrides =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        { "Vini Jr", "vini" },
        // "Treasure Hunters" season — repo filenames don't follow the
        // plain strip-everything rule for these, confirmed against the
        // actual uploaded filenames:
        { "Barry O'Fish", "barry" },       // files are barry_*.png, not barryofish_*.png
        { "Lil' Squibbly", "squibbly" },   // files are squibbly_*.png, not lilsquibbly_*.png
        { "Lil' Flacko", "lil'flacko" },   // files literally keep the apostrophe: lil'flacko_*.png
        // Repo's own image files are misspelled "kelper" (not "kepler")
        // — override matches the files as they exist today. If you'd
        // rather fix the typo on GitHub instead (rename the 3 files to
        // kepler_*.png), remove this line afterward.
        { "Kepler", "kelper" },
        // Carried over from the live release. Lookup is now spacing/
        // case/punctuation-insensitive (see SpriteImageSlug), so
        // "Half Peel'd" here also matches a CSV spelling of "HalfPeel'd".
        { "Half Peel'd", "halfpeel" },
        { "Re_Pete", "repete" },
        { "Transponder Snail", "transpondersnail" },
    };

    public static string Slugify(string text)
        => Regex.Replace((text ?? "").ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');

    // "Comparison key" for names — lowercase letters and digits only,
    // everything else (spaces, apostrophes, hyphens, punctuation)
    // dropped. Two names with the same key are treated as the same
    // name when MATCHING (chat commands, lookups), so a streamer
    // typing "!found nox, outoftime" or "lil flacko, gold" still
    // finds "Nox" / "Out of Time" / "Lil' Flacko". It is only ever
    // used to compare — display names always come from the CSV
    // exactly as written, so "Out of Time" stays "Out of Time".
    //
    // Uses char.IsLetterOrDigit (not [a-z0-9]) so a non-English
    // sprite name still produces a non-empty key.
    public static string NameKey(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new System.Text.StringBuilder(text.Length);
        foreach (char c in text)
            if (char.IsLetterOrDigit(c))
                sb.Append(char.ToLowerInvariant(c));
        return sb.ToString();
    }

    public static string SpriteImageSlug(string spriteName)
    {
        // CHANGED: overrides are matched with NameKey (ignoring case,
        // spaces, punctuation), so a one-character difference between
        // the override's key and the CSV spelling ("Re_Pete" vs
        // "Re-Pete", "Half Peel'd" vs "HalfPeel'd") can't silently
        // make an override stop applying.
        string key = NameKey(spriteName);
        foreach (var entry in SpriteSlugOverrides)
            if (NameKey(entry.Key) == key)
                return entry.Value;
        return Regex.Replace((spriteName ?? "").ToLowerInvariant(), "[^a-z0-9]", "");
    }

    // Filename code for a variant: the explicit table entry if there
    // is one, otherwise the variant's own name with everything but
    // letters/digits stripped ("Out of Time" -> "outoftime").
    public static string VariantSuffix(string variantName)
    {
        if (VariantToSuffix.TryGetValue(variantName ?? "", out var suffix))
            return suffix;
        return Regex.Replace((variantName ?? "").ToLowerInvariant(), "[^a-z0-9]", "");
    }

    // Builds a VariantData from a parsed CSV row's catalog fields —
    // deliberately excludes State, since the two callers handle it
    // differently: personal import sets it directly from the row,
    // master sync preserves whatever State already exists locally.
    //
    // imageOverride is the optional "Image" CSV column: an exact
    // filename in the repo's sprites/ folder ("nox_outoftime.webp").
    // When filled in it wins over every computed rule — that's the
    // escape hatch for odd filenames and non-PNG files, and it's why
    // new filename quirks no longer need a code change. Blank = use
    // the computed {slug}_{suffix}.png as before.
    public static VariantData BuildVariantFromRow(
        string spriteName, string variantName, string rarity,
        bool available, bool disabled, string imageOverride = null)
    {
        var variant = new VariantData
        {
            Rarity = rarity == "N/A" ? null : rarity,
            Available = available,
            Disabled = disabled,
        };

        if (available)
        {
            if (!string.IsNullOrWhiteSpace(imageOverride))
                variant.ImagePath = imageOverride.Trim();
            else
                variant.ImagePath = $"{SpriteImageSlug(spriteName)}_{VariantSuffix(variantName)}.png";
        }

        return variant;
    }
}

// ---- Data model: mirrors sprite_catalog.json's shape exactly ----

public class CatalogData
{
    public Dictionary<string, SeasonData> Seasons { get; set; }
}

public class SeasonData
{
    public string DisplayName { get; set; }
    public Dictionary<string, SpriteData> Sprites { get; set; }

    // NEW: "ended" when the master CSV's optional Status column says
    // this season's sprites can't be obtained any more; null (or
    // anything else) means active. Controls whether the season's
    // variants are offered by the hunt overlay (find/master) — never
    // whether an already-owned variant is shown or counted. See
    // SpriteTrackerStore.IsObtainableNow.
    public string Status { get; set; }
}

public class SpriteData
{
    public Dictionary<string, VariantData> Variants { get; set; }
}

public class VariantData
{
    public string Rarity { get; set; }
    public bool Available { get; set; }
    public bool Disabled { get; set; }
    public string State { get; set; } // "found" | "mastered" | "not-found"
    public string ImagePath { get; set; } // filename only, e.g. "batman_gummy.png"; null if not set

    // NEW: season IDs (besides the one this variant lives under)
    // where this SAME collectible is obtainable again — set by the
    // master CSV's "Returning" column. State stays stored once,
    // under the home season, so whatever the streamer already
    // found/mastered carries over automatically. Rebuilt from the
    // CSV on every merge, so it's never edited by hand. null = none.
    public List<string> AlsoIn { get; set; }
}

// One row of a query result — what the viewer-facing search returns.
public class SpriteMatch
{
    public string SeasonId { get; set; }
    public string Season { get; set; }
    public string SpriteName { get; set; }
    public string VariantName { get; set; }
    public string Rarity { get; set; }
    public string State { get; set; }
    public string ImagePath { get; set; }

    // NEW: false = this variant can't be obtained right now (its
    // season ended and no active season brought it back). Owned
    // ones are still returned; unowned-and-inactive ones are left
    // out of queries and the hunt rotation (see Query).
    public bool Active { get; set; }

    // NEW: other seasons this collectible is also obtainable in
    // (copied from VariantData.AlsoIn) — lets the season filter
    // treat a returning sprite as part of the new season too.
    public List<string> AlsoIn { get; set; }
}

public class SpriteTrackerStore
{
    // Matches the folder layout: {SB folder}/OSWData/FSprite/
    private const string ToolName = "FSprite";
    private const string CatalogFile = "sprite_catalog"; // -> sprite_catalog.json
    private const string PinFile = "hunt_pin";            // -> hunt_pin.json

    // OSWData.Save/Load already lock per file path internally
    // (SafeWriter's SemaphoreSlim), which protects individual reads
    // and writes. It does NOT make a "load, change a field, save"
    // sequence atomic on its own — two commands landing milliseconds
    // apart could still race and one update could get lost. This
    // static lock closes that gap for catalog-mutating operations.
    // It's static (not instance-level) because Streamer.bot may
    // construct a fresh instance of this class per action execution.
    private static readonly object MutateLock = new object();

    // REMOVED: the hard-coded KnownVariants vocabulary. QueryFreeText
    // now works out whether "!sprite <text>" is a variant or a sprite
    // by looking at the catalog's OWN names, so a new variant ("Infinite",
    // "Out of Time") works the moment its rows are in the CSV.

    // ---- Season status / "can this be obtained right now?" ----

    // A season is "ended" only when the master CSV's Status column
    // said so; anything else (blank, "active") means still running.
    public static bool IsSeasonEnded(SeasonData season)
        => string.Equals(season?.Status, "ended", StringComparison.OrdinalIgnoreCase);

    // True when this variant can currently be obtained: it exists
    // at all (Available) AND either its home season is active or a
    // season that brought it back (AlsoIn) is. This is what drives
    // the hunt rotation and the "X of Y collected" total. It never
    // decides whether an OWNED variant is shown — owned stays
    // visible forever, in every season.
    public static bool IsObtainableNow(CatalogData catalog, SeasonData homeSeason, VariantData variant)
    {
        if (variant == null || !variant.Available) return false;
        if (!IsSeasonEnded(homeSeason)) return true;

        if (variant.AlsoIn != null)
        {
            foreach (var seasonId in variant.AlsoIn)
            {
                if (catalog.Seasons.TryGetValue(seasonId, out var other) && !IsSeasonEnded(other))
                    return true;
            }
        }
        return false;
    }

    // Finds a dictionary key by name: exact match first, then a
    // spacing/case/punctuation-insensitive match (SpriteCatalogRules.
    // NameKey). Returns null if nothing matches.
    private static string FindKeyByName<T>(Dictionary<string, T> dict, string name)
    {
        if (dict == null || name == null) return null;
        if (dict.ContainsKey(name)) return name;

        string key = SpriteCatalogRules.NameKey(name);
        if (key.Length == 0) return null;

        foreach (var existing in dict.Keys)
            if (SpriteCatalogRules.NameKey(existing) == key)
                return existing;
        return null;
    }

    private CatalogData LoadCatalog()
    {
        // Empty-but-valid catalog as the default, so callers never
        // have to null-check — matches OSWData.LoadOrDefault's intent.
        return OSWData.LoadOrDefault(ToolName, CatalogFile,
            new CatalogData { Seasons = new Dictionary<string, SeasonData>() });
    }

    private void SaveCatalog(CatalogData catalog)
    {
        OSWData.Save(ToolName, CatalogFile, catalog);
    }

    // Wholesale replacement of the catalog — used by
    // SpriteCatalogImporter after building a fresh CatalogData from
    // CSV exports. Goes through the same lock and storage path as
    // every other mutation, so an import can't race with a
    // MarkFound/MarkMastered call landing at the same moment.
    public void ReplaceCatalog(CatalogData catalog)
    {
        lock (MutateLock)
        {
            SaveCatalog(catalog);
        }
    }

    // Merges rows from the shared master catalog (SpriteCatalogSync)
    // into whatever's already stored — unlike ReplaceCatalog, this
    // NEVER wipes a streamer's tracked progress. For each row: an
    // existing sprite/variant keeps its current State, only
    // Rarity/Available/Disabled/ImagePath get refreshed from the
    // master file; a variant that doesn't exist locally yet is
    // added as "not-found" — UNLESS SpriteCatalogRules.VariantRenames
    // says this variant name is a known rename of something the
    // sprite already has under the old name, in which case that
    // entry's State is carried across and the old entry removed,
    // so a rename never resets earned progress to "not-found".
    //
    // NEW CSV COLUMNS (all optional — a CSV without them behaves
    // exactly as before):
    //   Image     exact image filename for this row (see
    //             SpriteCatalogRules.BuildVariantFromRow).
    //   Returning the NAME of the season this sprite/variant first
    //             appeared in. The row does NOT create a second copy
    //             under its own season — it links to the existing
    //             entry (adds this season to its AlsoIn list), so the
    //             streamer's found/mastered state carries over and the
    //             sprite is never double-counted. If the named
    //             season/sprite/variant can't be found, the row is
    //             treated as an ordinary new row instead.
    //   Status    "Ended" on any row of a season marks the whole
    //             season ended (first non-blank value per season
    //             wins; blank = active). See IsObtainableNow.
    //
    // ORDER: ordinary rows are processed first, Returning rows
    // second, so the file's row order never matters.
    //
    // PRUNING: after merging, any remaining "not-found" variant
    // under a season THIS call covers that ISN'T in these rows
    // gets removed (and a sprite left with zero variants after
    // that is removed too) — e.g. a variant removed from the
    // master file entirely (not renamed, genuinely gone)
    // otherwise leaves the stale name behind forever, since
    // add/update alone never deletes anything. Deliberately
    // scoped to "not-found" only: a found/mastered variant that
    // disappears from the master file with no rename entry to
    // explain where it went is left completely alone, so a
    // mistake in the shared catalog (a dropped row, a bad export)
    // can never silently erase a streamer's earned progress —
    // that always needs a human to notice and decide, never an
    // automatic deletion.
    //
    // Master rows carry no State of their own (see
    // SpriteCatalogRules.BuildVariantFromRow) since a shared file
    // can't represent any one streamer's progress.
    public void MergeMasterRows(IEnumerable<Dictionary<string, string>> rows)
    {
        lock (MutateLock)
        {
            var catalog = LoadCatalog();
            var rowsList = rows as IList<Dictionary<string, string>> ?? rows.ToList();

            var seenSeasonIds = new HashSet<string>();
            var seenCombos = new HashSet<Tuple<string, string, string>>(); // seasonId, sprite, variant
            var createdSeasonIds = new List<string>();                     // seasons that didn't exist locally before this merge
            var statusBySeason = new Dictionary<string, string>();         // seasonId -> "ended" | "active"
            var returningRows = new List<Dictionary<string, string>>();

            // ---- Pass 1: make sure every season exists, read each
            // season's Status, and apply all ORDINARY rows. Rows with
            // a Returning value are held back for pass 2 so the home
            // entries they link to are guaranteed to exist by then. ----
            foreach (var row in rowsList)
            {
                string seasonName = CsvUtil.GetField(row, "Season");
                string seasonId = SpriteCatalogRules.Slugify(seasonName);

                seenSeasonIds.Add(seasonId);

                if (!catalog.Seasons.TryGetValue(seasonId, out var season))
                {
                    season = new SeasonData { DisplayName = seasonName, Sprites = new Dictionary<string, SpriteData>() };
                    catalog.Seasons[seasonId] = season;
                    createdSeasonIds.Add(seasonId);
                }
                else if (string.IsNullOrWhiteSpace(season.DisplayName))
                {
                    season.DisplayName = seasonName;
                }

                string statusText = CsvUtil.GetField(row, "Status").Trim();
                if (statusText.Length > 0 && !statusBySeason.ContainsKey(seasonId))
                {
                    bool ended = statusText.Equals("ended", StringComparison.OrdinalIgnoreCase)
                              || statusText.Equals("inactive", StringComparison.OrdinalIgnoreCase);
                    statusBySeason[seasonId] = ended ? "ended" : "active";
                }

                if (CsvUtil.GetField(row, "Returning").Trim().Length > 0)
                    returningRows.Add(row);
                else
                    ApplyOrdinaryRow(season, seasonId, row, seenCombos);
            }

            // ---- Pass 2: Returning rows. AlsoIn links are rebuilt
            // from scratch every merge (so deleting a Returning value
            // from the CSV un-links it next sync) — but only the links
            // that point at seasons THIS batch covers, since another
            // CSV file might own links for other seasons. ----
            foreach (var season in catalog.Seasons.Values)
            {
                foreach (var sprite in season.Sprites.Values)
                {
                    foreach (var variant in sprite.Variants.Values)
                    {
                        if (variant.AlsoIn == null) continue;
                        variant.AlsoIn.RemoveAll(id => seenSeasonIds.Contains(id));
                        if (variant.AlsoIn.Count == 0) variant.AlsoIn = null;
                    }
                }
            }

            foreach (var row in returningRows)
            {
                string seasonName = CsvUtil.GetField(row, "Season");
                string seasonId = SpriteCatalogRules.Slugify(seasonName);
                var season = catalog.Seasons[seasonId];

                if (!TryLinkReturningRow(catalog, seasonId, row))
                    ApplyOrdinaryRow(season, seasonId, row, seenCombos); // couldn't find the home entry — keep it as a plain row
            }

            foreach (var seasonId in seenSeasonIds)
                catalog.Seasons[seasonId].Status = statusBySeason.TryGetValue(seasonId, out var st) ? st : null;

            // Pruning pass — see method header comment for the full
            // reasoning. Only removes "not-found" variants that
            // aren't in this batch's rows, scoped to the season(s)
            // this batch actually covers (never touches a season
            // this call didn't receive any rows for).
            foreach (var seasonId in seenSeasonIds)
            {
                if (!catalog.Seasons.TryGetValue(seasonId, out var season)) continue;

                var emptySprites = new List<string>();

                foreach (var spriteEntry in season.Sprites)
                {
                    string spriteName = spriteEntry.Key;
                    var sprite = spriteEntry.Value;

                    var staleVariantNames = sprite.Variants.Keys
                        .Where(variantName => !seenCombos.Contains(Tuple.Create(seasonId, spriteName, variantName)))
                        .Where(variantName => sprite.Variants[variantName].State == "not-found")
                        .ToList();

                    foreach (var variantName in staleVariantNames)
                        sprite.Variants.Remove(variantName);

                    if (sprite.Variants.Count == 0)
                        emptySprites.Add(spriteName);
                }

                foreach (var spriteName in emptySprites)
                    season.Sprites.Remove(spriteName);
            }

            SaveCatalog(catalog);

            // A season that's brand new to this streamer's catalog gets
            // ticked automatically in the hunt settings — otherwise, once
            // settings have ever been saved (an explicit season list),
            // a new season would sit unticked and the rotation would
            // silently skip it. Only for seasons created by THIS merge,
            // so a season the streamer deliberately unticked later stays
            // unticked. null list = "never configured, all seasons on",
            // nothing to do.
            if (createdSeasonIds.Count > 0)
            {
                var settings = GetHuntSettings();
                if (settings.EnabledSeasonIds != null)
                {
                    bool changed = false;
                    foreach (var id in createdSeasonIds)
                    {
                        if (!settings.EnabledSeasonIds.Contains(id))
                        {
                            settings.EnabledSeasonIds.Add(id);
                            changed = true;
                        }
                    }
                    if (changed)
                        OSWData.Save(ToolName, HuntSettingsFile, settings);
                }
            }
        }
    }

    // Applies one ordinary (non-Returning) master row: creates the
    // sprite if needed, refreshes the variant's catalog facts while
    // keeping its State, or — for a brand-new variant — carries State
    // across a known rename, else starts it "not-found".
    private void ApplyOrdinaryRow(
        SeasonData season, string seasonId, Dictionary<string, string> row,
        HashSet<Tuple<string, string, string>> seenCombos)
    {
        string spriteName = CsvUtil.GetField(row, "Sprite");
        string variantName = CsvUtil.GetField(row, "Variant");

        seenCombos.Add(Tuple.Create(seasonId, spriteName, variantName));

        if (!season.Sprites.TryGetValue(spriteName, out var sprite))
        {
            sprite = new SpriteData { Variants = new Dictionary<string, VariantData>() };
            season.Sprites[spriteName] = sprite;
        }

        string rarity = CsvUtil.GetField(row, "Rarity");
        bool available = CsvUtil.IsYes(CsvUtil.GetField(row, "Available"));
        bool disabled = CsvUtil.IsYes(CsvUtil.GetField(row, "Disabled"));

        var fresh = SpriteCatalogRules.BuildVariantFromRow(
            spriteName, variantName, rarity, available, disabled, CsvUtil.GetField(row, "Image"));

        if (sprite.Variants.TryGetValue(variantName, out var existing))
        {
            fresh.State = existing.State; // already under the current name — preserve tracked progress
            fresh.AlsoIn = existing.AlsoIn; // links are rebuilt in pass 2 — don't drop them here
        }
        else
        {
            // Not present under the current name yet — check
            // whether this is actually a known rename of
            // something the streamer already has under the
            // OLD name (e.g. "Bounty" -> "Bounty Hunter"),
            // rather than a genuinely brand-new variant. If
            // so, carry the old entry's State across and
            // remove it, so a rename never resets earned
            // progress back to "not-found".
            string carriedState = null;
            foreach (var renameEntry in SpriteCatalogRules.VariantRenames)
            {
                if (!string.Equals(renameEntry.Value, variantName, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (sprite.Variants.TryGetValue(renameEntry.Key, out var oldEntry))
                {
                    carriedState = oldEntry.State;
                    fresh.AlsoIn = oldEntry.AlsoIn;
                    sprite.Variants.Remove(renameEntry.Key);
                    break;
                }
            }

            fresh.State = carriedState ?? "not-found";
        }

        sprite.Variants[variantName] = fresh;
    }

    // Handles one Returning row. Returns true if the row was dealt
    // with (linked, or deliberately ignored), false if the caller
    // should fall back to treating it as an ordinary row because the
    // season/sprite/variant it points at doesn't exist.
    private bool TryLinkReturningRow(CatalogData catalog, string seasonId, Dictionary<string, string> row)
    {
        string homeSeasonId = SpriteCatalogRules.Slugify(CsvUtil.GetField(row, "Returning"));
        if (homeSeasonId == seasonId) return false; // pointing at itself — meaningless, treat as ordinary

        if (!catalog.Seasons.TryGetValue(homeSeasonId, out var home)) return false;

        string spriteKey = FindKeyByName(home.Sprites, CsvUtil.GetField(row, "Sprite"));
        if (spriteKey == null) return false;

        var homeSprite = home.Sprites[spriteKey];
        string variantKey = FindKeyByName(homeSprite.Variants, CsvUtil.GetField(row, "Variant"));
        if (variantKey == null) return false; // a brand-new variant of an old sprite — becomes an ordinary row in the new season

        var homeVariant = homeSprite.Variants[variantKey];

        bool availableThisSeason = CsvUtil.IsYes(CsvUtil.GetField(row, "Available"));
        if (!availableThisSeason)
            return true; // listed, but not obtainable this season — no link, so it stays inactive

        string rarity = CsvUtil.GetField(row, "Rarity");
        string image = CsvUtil.GetField(row, "Image");

        // The variant exists at home but was marked unavailable there
        // (a "blacked out" cell) — this season makes it real. Rebuild
        // its facts from this row; State is untouched.
        if (!homeVariant.Available)
        {
            var rebuilt = SpriteCatalogRules.BuildVariantFromRow(
                spriteKey, variantKey, rarity, true, CsvUtil.IsYes(CsvUtil.GetField(row, "Disabled")), image);
            homeVariant.Available = true;
            homeVariant.Rarity = rebuilt.Rarity;
            homeVariant.ImagePath = rebuilt.ImagePath;
        }
        else
        {
            if (string.IsNullOrWhiteSpace(homeVariant.Rarity) && rarity != "N/A" && !string.IsNullOrWhiteSpace(rarity))
                homeVariant.Rarity = rarity;
            if (!string.IsNullOrWhiteSpace(image))
                homeVariant.ImagePath = image.Trim(); // new art for the return
        }

        if (homeVariant.AlsoIn == null) homeVariant.AlsoIn = new List<string>();
        if (!homeVariant.AlsoIn.Contains(seasonId)) homeVariant.AlsoIn.Add(seasonId);
        return true;
    }

    // ================================================================
    // STREAMER COMMANDS — exact updates, sprite + variant both required
    // ================================================================

    public bool MarkFound(string spriteName, string variantName, out string message)
        => SetState(spriteName, variantName, "found", out message);

    public bool MarkMastered(string spriteName, string variantName, out string message)
        => SetState(spriteName, variantName, "mastered", out message);

    // Added to match the live release's !notfound command.
    public bool MarkNotFound(string spriteName, string variantName, out string message)
        => SetState(spriteName, variantName, "not-found", out message);

    private bool SetState(string spriteName, string variantName, string newState, out string message)
    {
        lock (MutateLock)
        {
            var catalog = LoadCatalog();
            var variant = FindVariant(catalog, spriteName, variantName,
                out var actualSprite, out var actualVariant);

            if (variant == null)
            {
                message = $"Couldn't find \"{spriteName}\" ({variantName}) in the catalog.";
                return false;
            }
            if (!variant.Available)
            {
                message = $"{actualSprite} ({actualVariant}) doesn't exist as a variant.";
                return false;
            }

            variant.State = newState;
            SaveCatalog(catalog);
            message = $"{actualSprite} ({actualVariant}) marked {newState}.";
            return true;
        }
    }

    // Sprite+variant lookup across all seasons, ignoring case,
    // spacing and punctuation (SpriteCatalogRules.NameKey) — so
    // "nox, outoftime" finds "Nox" / "Out of Time". Prefers a match
    // that actually exists (Available) over one that doesn't.
    // Returns the underlying VariantData (mutable, so callers can
    // update .State directly) plus the canonical casing of both names.
    private VariantData FindVariant(
        CatalogData catalog, string spriteName, string variantName,
        out string actualSpriteName, out string actualVariantName)
    {
        string spriteKey = SpriteCatalogRules.NameKey(spriteName);
        string variantKey = SpriteCatalogRules.NameKey(variantName);

        VariantData fallback = null;
        string fallbackSprite = null, fallbackVariant = null;

        foreach (var season in catalog.Seasons.Values)
        {
            foreach (var spriteEntry in season.Sprites)
            {
                if (SpriteCatalogRules.NameKey(spriteEntry.Key) != spriteKey)
                    continue;

                foreach (var variantEntry in spriteEntry.Value.Variants)
                {
                    if (SpriteCatalogRules.NameKey(variantEntry.Key) != variantKey)
                        continue;

                    if (variantEntry.Value.Available)
                    {
                        actualSpriteName = spriteEntry.Key;
                        actualVariantName = variantEntry.Key;
                        return variantEntry.Value;
                    }

                    if (fallback == null)
                    {
                        fallback = variantEntry.Value;
                        fallbackSprite = spriteEntry.Key;
                        fallbackVariant = variantEntry.Key;
                    }
                }
            }
        }

        actualSpriteName = fallbackSprite;
        actualVariantName = fallbackVariant;
        return fallback;
    }

    // ================================================================
    // VIEWER QUERIES — broad (sprite only, or variant only) or exact
    // ================================================================

    // spriteName and/or variantName may be null/empty to broaden the
    // search. Names match ignoring case/spacing/punctuation.
    // includeUnfound controls whether "not-found" entries show
    // up (false = only report what's actually been obtained, which is
    // the right default for viewer-facing "what does the streamer have").
    //
    // NEW — inactive variants: a variant that can't be obtained right
    // now (its season ended and nothing brought it back) is still
    // returned when it's OWNED (found/mastered), so "everything I have"
    // keeps listing it. When it's NOT owned it's left out, even with
    // includeUnfound: true — there's nothing to hunt for — unless the
    // caller passes includeInactiveUnfound: true (used by the pin
    // lookup, so a pinned sprite doesn't vanish). Every result carries
    // Active so callers can tell the two apart.
    public List<SpriteMatch> Query(string spriteName, string variantName,
        bool includeUnfound = false, bool includeInactiveUnfound = false)
        => QueryCore(LoadCatalog(), spriteName, variantName, includeUnfound, includeInactiveUnfound);

    private List<SpriteMatch> QueryCore(CatalogData catalog, string spriteName, string variantName,
        bool includeUnfound, bool includeInactiveUnfound)
    {
        var results = new List<SpriteMatch>();

        bool wantSprite = !string.IsNullOrWhiteSpace(spriteName);
        bool wantVariant = !string.IsNullOrWhiteSpace(variantName);
        string spriteKey = SpriteCatalogRules.NameKey(spriteName);
        string variantKey = SpriteCatalogRules.NameKey(variantName);

        foreach (var seasonEntry in catalog.Seasons)
        {
            string seasonId = seasonEntry.Key;
            var season = seasonEntry.Value;

            foreach (var spriteEntry in season.Sprites)
            {
                if (wantSprite && SpriteCatalogRules.NameKey(spriteEntry.Key) != spriteKey)
                    continue;

                foreach (var variantEntry in spriteEntry.Value.Variants)
                {
                    if (!variantEntry.Value.Available)
                        continue; // "blacked out" cells — this combo doesn't exist

                    if (wantVariant && SpriteCatalogRules.NameKey(variantEntry.Key) != variantKey)
                        continue;

                    bool notFound = variantEntry.Value.State == "not-found";
                    if (!includeUnfound && notFound)
                        continue;

                    bool active = IsObtainableNow(catalog, season, variantEntry.Value);
                    if (!active && notFound && !includeInactiveUnfound)
                        continue; // can't be hunted right now and isn't owned — nothing to show

                    results.Add(new SpriteMatch
                    {
                        SeasonId = seasonId,
                        Season = season.DisplayName,
                        SpriteName = spriteEntry.Key,
                        VariantName = variantEntry.Key,
                        Rarity = variantEntry.Value.Rarity,
                        State = variantEntry.Value.State,
                        ImagePath = variantEntry.Value.ImagePath,
                        Active = active,
                        AlsoIn = variantEntry.Value.AlsoIn
                    });
                }
            }
        }

        return results;
    }

    // Single free-text entry point for "!sprite <text>" where we don't
    // yet know if <text> is a sprite name or a variant name. CHANGED:
    // instead of a hard-coded variant list, it checks the catalog's
    // own names — if <text> matches a variant name and NOT a sprite
    // name, it's a variant search; anything else is a sprite search.
    public List<SpriteMatch> QueryFreeText(string text, bool includeUnfound = false)
    {
        text = (text ?? "").Trim();
        string key = SpriteCatalogRules.NameKey(text);

        var catalog = LoadCatalog();
        bool isSprite = false, isVariant = false;

        foreach (var season in catalog.Seasons.Values)
        {
            foreach (var spriteEntry in season.Sprites)
            {
                if (SpriteCatalogRules.NameKey(spriteEntry.Key) == key) isSprite = true;

                foreach (var variantName in spriteEntry.Value.Variants.Keys)
                    if (SpriteCatalogRules.NameKey(variantName) == key) isVariant = true;
            }
        }

        if (isVariant && !isSprite)
            return QueryCore(catalog, null, text, includeUnfound, false);

        return QueryCore(catalog, text, null, includeUnfound, false);
    }

    // ================================================================
    // OVERLAY SUPPORT — "searching for" list + optional pin
    // ================================================================

    // Everything matching the current hunt GOAL (see GetHuntGoal),
    // across all seasons ENABLED in HuntSettings. null
    // EnabledSeasonIds means "never configured" -> show every
    // season by default; an explicit (even empty) list is
    // respected as-is, including a deliberate "show nothing" if
    // the streamer unchecked every season in settings.
    //
    // NEW: only variants that can be obtained RIGHT NOW are
    // offered (m.Active), for both goals — so once a season ends,
    // its sprites drop out of "find" AND "master" rotation (unless
    // a new active season brought them back), while staying owned.
    // A returning sprite counts as part of whichever of its seasons
    // is ticked: ticking just the new season is enough to hunt the
    // returnees that season brought back.
    public List<SpriteMatch> GetHuntList()
    {
        var settings = GetHuntSettings();
        string targetState = GetHuntGoal(settings) == "master" ? "found" : "not-found";

        var all = Query(spriteName: null, variantName: null, includeUnfound: true)
            .Where(m => m.Active)
            .Where(m => m.State == targetState);

        var enabled = settings.EnabledSeasonIds;
        if (enabled != null)
        {
            all = all.Where(m => enabled.Contains(m.SeasonId)
                || (m.AlsoIn != null && m.AlsoIn.Any(id => enabled.Contains(id))));
        }

        return all.ToList();
    }

    // Normalizes HuntSettings.HuntGoal to exactly "find" or
    // "master" — "find" (rotate through not-yet-found variants)
    // is the default for anything unset or unrecognized.
    // "master" rotates through found-but-not-yet-mastered variants
    // instead, so a streamer can showcase what they're actively
    // working toward mastering rather than what's still missing.
    // This is independent of PinHunt/GetPinnedHunt — a manual pin
    // still overrides whichever pool the rotation is set to.
    public string GetHuntGoal() => GetHuntGoal(GetHuntSettings());

    private static string GetHuntGoal(HuntSettings settings)
        => string.Equals(settings?.HuntGoal, "master", StringComparison.OrdinalIgnoreCase) ? "master" : "find";

    // Which seasons the hunt overlay's rotation should draw from —
    // edited via the settings UI (SpriteHuntSettingsForm).
    private const string HuntSettingsFile = "hunt_settings"; // -> hunt_settings.json

    public HuntSettings GetHuntSettings()
        => OSWData.LoadOrDefault(ToolName, HuntSettingsFile, new HuntSettings { EnabledSeasonIds = null, HuntGoal = "find" });

    public void SaveHuntSettings(HuntSettings settings)
    {
        lock (MutateLock)
        {
            OSWData.Save(ToolName, HuntSettingsFile, settings);
        }
    }

    // Read-only snapshot of the full catalog for the settings UI to
    // edit directly (each VariantData is a live reference — editing
    // .State on an object from this snapshot and passing the same
    // CatalogData back to ReplaceCatalog persists the edit, no
    // separate diff/merge step needed).
    public CatalogData GetCatalogSnapshot() => LoadCatalog();

    private class PinData
    {
        public string SpriteName { get; set; }
        public string VariantName { get; set; }
    }

    public bool PinHunt(string spriteName, string variantName, out string message)
    {
        lock (MutateLock)
        {
            var catalog = LoadCatalog();
            var variant = FindVariant(catalog, spriteName, variantName,
                out var actualSprite, out var actualVariant);

            if (variant == null)
            {
                message = $"Couldn't find \"{spriteName}\" ({variantName}) to pin.";
                return false;
            }

            OSWData.Save(ToolName, PinFile, new PinData { SpriteName = actualSprite, VariantName = actualVariant });

            message = $"Now pinning {actualSprite} ({actualVariant}) on the hunt overlay.";
            return true;
        }
    }

    public void ClearPin()
    {
        lock (MutateLock)
        {
            OSWData.Delete(ToolName, PinFile);
        }
    }

    // Returns the pinned sprite if one is set, otherwise null — an
    // overlay reading null should fall back to its own rotation
    // through GetHuntList(). OSWData.Load<T> already returns null
    // for a reference type when the file doesn't exist, so no
    // separate Exists() check is needed here.
    public SpriteMatch GetPinnedHunt()
    {
        var pin = OSWData.Load<PinData>(ToolName, PinFile);
        if (pin == null) return null;

        return Query(pin.SpriteName, pin.VariantName, includeUnfound: true, includeInactiveUnfound: true).FirstOrDefault();
    }

    // Combined found+mastered count across all seasons, for the
    // overlay's "X of Y collected" line underneath the hunt panel.
    // CHANGED: Y = everything owned + everything still obtainable
    // right now. An unowned variant from an ended season can't be
    // collected, so it no longer drags the total up — but one you
    // DO own always counts, even if its season ended.
    public CatalogStats GetStats()
    {
        var catalog = LoadCatalog();
        int collected = 0, total = 0;

        foreach (var season in catalog.Seasons.Values)
        {
            foreach (var sprite in season.Sprites.Values)
            {
                foreach (var variant in sprite.Variants.Values)
                {
                    if (!variant.Available) continue;

                    if (variant.State == "found" || variant.State == "mastered")
                    {
                        collected++;
                        total++;
                    }
                    else if (IsObtainableNow(catalog, season, variant))
                    {
                        total++;
                    }
                }
            }
        }

        return new CatalogStats { Collected = collected, Total = total };
    }
}

public class CatalogStats
{
    public int Collected { get; set; }
    public int Total { get; set; }
}


public class HuntSettings
{
    // Season IDs (catalog.Seasons keys, e.g. "override",
    // "runners-archive") the hunt overlay's rotation should draw
    // from. null = never configured, show every season. An
    // explicit list (even an empty one) is honored as given.
    public List<string> EnabledSeasonIds { get; set; }
    public string HuntGoal { get; set; }
}

public class SpriteCatalogImporter
{
    // ================================================================
    // PUBLIC ENTRY POINT
    // ================================================================

    // Shows a native multi-select "open file" dialog for CSV exports,
    // builds a catalog from whatever was selected, and replaces
    // sprite_catalog.json wholesale via SpriteTrackerStore. Returns
    // false (with a reason in message) if the user cancels or a
    // file fails to parse — nothing is written in that case.
    public bool ImportFromCsv(out string message)
    {
        DpiHelper.EnsureDpiAware();

        string[] selectedFiles = null;
        DialogResult dlg = DialogResult.Cancel;
        string dialogError = null;

        var t = new Thread(() =>
        {
            try
            {
                using (var ofd = new OpenFileDialog
                {
                    Title = "Select your Sprite Tracker CSV export(s) — one per season",
                    Filter = "CSV files (*.csv)|*.csv|All files (*.*)|*.*",
                    Multiselect = true
                })
                {
                    dlg = ofd.ShowDialog();
                    if (dlg == DialogResult.OK)
                        selectedFiles = ofd.FileNames;
                }
            }
            catch (Exception ex)
            {
                dialogError = ex.Message;
                dlg = DialogResult.Cancel;
            }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();

        if (dialogError != null)
        {
            message = $"File dialog failed: {dialogError}";
            return false;
        }

        if (dlg != DialogResult.OK || selectedFiles == null || selectedFiles.Length == 0)
        {
            message = "Import cancelled — no files selected.";
            return false;
        }

        CatalogData catalog;
        try
        {
            catalog = BuildCatalog(selectedFiles);
        }
        catch (Exception ex)
        {
            message = $"Import failed while reading CSVs: {ex.Message}";
            return false;
        }

        new SpriteTrackerStore().ReplaceCatalog(catalog);

        message = SummarizeCatalog(catalog, selectedFiles.Length);
        return true;
    }

    // ================================================================
    // CATALOG BUILDING (port of build_catalog() in the Python script)
    // ================================================================

    private CatalogData BuildCatalog(string[] csvPaths)
    {
        var catalog = new CatalogData { Seasons = new Dictionary<string, SeasonData>() };

        foreach (var path in csvPaths)
        {
            foreach (var row in CsvUtil.ReadCsvFile(path))
            {
                string seasonName = CsvUtil.GetField(row, "Season");
                string seasonId = SpriteCatalogRules.Slugify(seasonName);
                string spriteName = CsvUtil.GetField(row, "Sprite");
                string variantName = CsvUtil.GetField(row, "Variant");

                if (!catalog.Seasons.TryGetValue(seasonId, out var season))
                {
                    season = new SeasonData { DisplayName = seasonName, Sprites = new Dictionary<string, SpriteData>() };
                    catalog.Seasons[seasonId] = season;
                }

                if (!season.Sprites.TryGetValue(spriteName, out var sprite))
                {
                    sprite = new SpriteData { Variants = new Dictionary<string, VariantData>() };
                    season.Sprites[spriteName] = sprite;
                }

                string rarity = CsvUtil.GetField(row, "Rarity");
                bool available = CsvUtil.IsYes(CsvUtil.GetField(row, "Available"));
                bool disabled = CsvUtil.IsYes(CsvUtil.GetField(row, "Disabled"));

                // CHANGED: also passes the optional "Image" column through,
                // and reads the optional "Status" column (first non-blank
                // value per season wins) so a personal import of the master
                // file keeps ended seasons inactive. The master-only
                // "Returning" column is deliberately NOT handled here — a
                // personal export tracks each season's State separately.
                var variant = SpriteCatalogRules.BuildVariantFromRow(
                    spriteName, variantName, rarity, available, disabled, CsvUtil.GetField(row, "Image"));
                variant.State = CsvUtil.GetField(row, "State").Trim();

                string statusText = CsvUtil.GetField(row, "Status").Trim();
                if (season.Status == null && statusText.Length > 0)
                {
                    season.Status = (statusText.Equals("ended", StringComparison.OrdinalIgnoreCase)
                                  || statusText.Equals("inactive", StringComparison.OrdinalIgnoreCase)) ? "ended" : "active";
                }

                sprite.Variants[variantName] = variant;
            }
        }

        return catalog;
    }

    private static string SummarizeCatalog(CatalogData catalog, int fileCount)
    {
        var sb = new StringBuilder();
        sb.Append($"Imported {fileCount} CSV file(s). ");

        foreach (var season in catalog.Seasons.Values)
        {
            int total = 0, found = 0, mastered = 0;
            foreach (var sprite in season.Sprites.Values)
            {
                foreach (var variant in sprite.Variants.Values)
                {
                    if (!variant.Available) continue;
                    total++;
                    if (variant.State == "found") found++;
                    else if (variant.State == "mastered") mastered++;
                }
            }
            sb.Append($"{season.DisplayName}: {found} found, {mastered} mastered, {total} available. ");
        }

        return sb.ToString().Trim();
    }

}

public class SpriteCatalogSync
{
    private const string ToolName = "FSprite";
    private const string SyncStateFile = "catalog_sync_state"; // -> catalog_sync_state.json
    private const string Owner = "OSUPhoenix";
    private const string Repo = "Fortnite-Sprite-Overlay";
    private const string CatalogFolder = "catalog";
    private static readonly HttpClient _http = new HttpClient
    {
        Timeout = TimeSpan.FromSeconds(10)
    };
    static SpriteCatalogSync()
    {
        // GitHub's API 403s without a User-Agent header.
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("OSUP-SpriteTracker/1.0 (+https://github.com/OSUPhoenix)");
    }

    private class GhEntry
    {
        public string name { get; set; }
        public string type { get; set; }
        public string sha { get; set; }
        public string download_url { get; set; }
    }

    private Dictionary<string, string> LoadSyncState() => OSWData.LoadOrDefault(ToolName, SyncStateFile, new Dictionary<string, string>());
    private void SaveSyncState(Dictionary<string, string> state) => OSWData.Save(ToolName, SyncStateFile, state);
    public void ClearSyncState() => SaveSyncState(new Dictionary<string, string>());
    public bool SyncFromGitHub(out string message)
    {
        List<GhEntry> entries;
        try
        {
            var url = $"https://api.github.com/repos/{Owner}/{Repo}/contents/{CatalogFolder}";
            var json = _http.GetStringAsync(url).GetAwaiter().GetResult();
            entries = JsonConvert.DeserializeObject<List<GhEntry>>(json) ?? new List<GhEntry>();
        }
        catch (Exception ex)
        {
            message = $"Catalog sync skipped — couldn't reach GitHub: {ex.Message}";
            return false;
        }

        var csvEntries = entries.Where(e => string.Equals(e.type, "file", StringComparison.OrdinalIgnoreCase)).Where(e => (e.name ?? "").EndsWith(".csv", StringComparison.OrdinalIgnoreCase)).ToList();
        var syncState = LoadSyncState();
        var store = new SpriteTrackerStore();
        int updatedFiles = 0;
        int skippedFiles = 0;
        var errors = new List<string>();
        foreach (var entry in csvEntries)
        {
            if (syncState.TryGetValue(entry.name, out var knownSha) && knownSha == entry.sha)
            {
                skippedFiles++;
                continue; // unchanged since last sync — nothing to do
            }

            try
            {
                var csvText = _http.GetStringAsync(entry.download_url).GetAwaiter().GetResult();
                store.MergeMasterRows(CsvUtil.ReadCsvText(csvText));
                syncState[entry.name] = entry.sha;
                updatedFiles++;
            }
            catch (Exception ex)
            {
                errors.Add($"{entry.name}: {ex.Message}");
            }
        }

        SaveSyncState(syncState);
        message = updatedFiles == 0 ? $"Sprite catalog already up to date ({skippedFiles} file(s) checked, no changes)." : $"Sprite catalog updated: {updatedFiles} file(s) changed, {skippedFiles} unchanged.";
        if (errors.Count > 0)
            message += $" Errors: {string.Join("; ", errors)}";
        return errors.Count == 0;
    }
}

internal static class DpiHelper
{
    [DllImport("user32.dll")]
    private static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")]
    private static extern nint SetThreadDpiAwarenessContext(nint dpiContext);
    private static readonly nint PER_MON_V2 = (nint)(-4);
    private static bool _dpiInitDone = false;
    public static void EnsureDpiAware()
    {
        if (_dpiInitDone)
            return;
        try
        {
            if (SetThreadDpiAwarenessContext(PER_MON_V2) != 0)
            {
                _dpiInitDone = true;
                return;
            }
        }
        catch
        { /* ignore */
        }

        try
        {
            SetProcessDPIAware();
        }
        catch
        { /* ignore */
        }

        _dpiInitDone = true;
    }
}

public class VariantRowViewModel
{
    public string SpriteName { get; set; }
    public string VariantName { get; set; }
    public string Rarity { get; set; }

    [Browsable(false)]
    public VariantData Target { get; set; }

    private static readonly Dictionary<string, string> StateToDisplayMap = new Dictionary<string, string>
    {
        {
            "not-found",
            "Not Found"
        },
        {
            "found",
            "Found"
        },
        {
            "mastered",
            "Mastered"
        },
    };
    private static readonly Dictionary<string, string> DisplayToStateMap = new Dictionary<string, string>
    {
        {
            "Not Found",
            "not-found"
        },
        {
            "Found",
            "found"
        },
        {
            "Mastered",
            "mastered"
        },
    };
    // Reads/writes Target.State directly — editing this cell in
    // the grid is the same as calling MarkFound/MarkMastered on
    // this exact sprite/variant, just done visually and in bulk.
    public string Status
    {
        get
        {
            if (Target == null)
                return "Not Found";
            string state = Target.State ?? "not-found";
            return StateToDisplayMap.TryGetValue(state, out var display) ? display : "Not Found";
        }

        set
        {
            if (Target == null)
                return;
            Target.State = DisplayToStateMap.TryGetValue(value ?? "Not Found", out var state) ? state : "not-found";
        }
    }
}

public class SpriteHuntSettingsForm : Form
{
    private readonly CatalogData catalog;
    private readonly HuntSettings workingSettings;
    private readonly Dictionary<string, CheckBox> seasonCheckboxes = new Dictionary<string, CheckBox>();
    private RadioButton radioGoalFind;
    private RadioButton radioGoalMaster;
    public CatalogData ResultCatalog { get; private set; }
    public HuntSettings ResultSettings { get; private set; }

    public SpriteHuntSettingsForm(CatalogData catalog, HuntSettings settings)
    {
        this.catalog = catalog;
        this.workingSettings = new HuntSettings
        {
            EnabledSeasonIds = settings?.EnabledSeasonIds == null ? null : new List<string>(settings.EnabledSeasonIds),
            // FIX: the goal wasn't copied, so reopening Settings always showed "Find"
            // and Save silently reset a "master" goal back to "find".
            HuntGoal = settings?.HuntGoal
        };
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = OSWTheme.Fn;
        Text = "Sprite Tracker — Hunt Settings";
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimumSize = new Size(820, 620);
        Width = 960;
        Height = 720;
        DoubleBuffered = true;
        BackColor = OSWTheme.CBg;
        this.Paint += OSWTheme.PaintWatermark;
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.Transparent,
            ColumnCount = 1,
            RowCount = 3,
            Padding = new Padding(16)
        };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // header
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // rotation goal
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // season filter
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f)); // tabs
        Controls.Add(root);
        root.Controls.Add(BuildHeader(), 0, 0);
        root.Controls.Add(BuildGoalSection(), 0, 1);
        root.Controls.Add(BuildSeasonFilterSection(), 0, 2);
        root.Controls.Add(BuildSeasonTabs(), 0, 3);
        var footer = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 56,
            BackColor = Color.Transparent
        };
        footer.Paint += OSWTheme.PaintFooterGradient;
        var footerFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(16, 12, 16, 10),
            BackColor = Color.Transparent
        };
        var btnSave = MakeBtn("Save", SaveAndClose, primary: true);
        var btnCancel = MakeBtn("Cancel", () => DialogResult = DialogResult.Cancel, primary: false);
        btnSave.Width = btnCancel.Width = 100;
        footerFlow.Controls.Add(btnSave);
        footerFlow.Controls.Add(btnCancel);
        footer.Controls.Add(footerFlow);
        Controls.Add(footer);
    }

    // ================================================================
    // HEADER 
    // ================================================================
    private Control BuildHeader()
    {
        var header = new Panel
        {
            Dock = DockStyle.Top,
            Height = 64,
            BackColor = Color.Transparent
        };
        header.Paint += OSWTheme.PaintHeaderBg;
        var title = new Label
        {
            Text = "Hunt Settings",
            Font = OSWTheme.FnT,
            ForeColor = OSWTheme.CTxt,
            BackColor = Color.Transparent,
            AutoSize = true,
            Location = new Point(4, 16)
        };
        header.Controls.Add(title);
        var logo = new PictureBox
        {
            ImageLocation = OSWTheme.LogoUrl,
            SizeMode = PictureBoxSizeMode.Zoom,
            BackColor = Color.Transparent,
            Width = 40,
            Height = 40
        };
        header.Controls.Add(logo);
        try
        {
            logo.LoadAsync();
        }
        catch
        { /* cosmetic only — never block settings on a logo fetch */
        }

        void PositionLogo() => logo.Location = new Point(header.ClientSize.Width - logo.Width - 8, (header.Height - logo.Height) / 2);
        header.Resize += (s, e) => PositionLogo();
        PositionLogo();
        return header;
    }

    // ================================================================
    // ROTATION GOAL 
    // ================================================================
    private Control BuildGoalSection()
    {
        var panel = SectionPanel("Hunt overlay rotation");
        var flow = new FlowLayoutPanel
        {
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Padding = new Padding(4)
        };
        bool masterMode = string.Equals(workingSettings.HuntGoal, "master", StringComparison.OrdinalIgnoreCase);
        radioGoalFind = new RadioButton
        {
            Text = "Find — rotate through sprites not yet found",
            Font = OSWTheme.Fn,
            ForeColor = OSWTheme.CTxt,
            AutoSize = true,
            Checked = !masterMode,
            Margin = new Padding(0, 4, 24, 4)
        };
        radioGoalMaster = new RadioButton
        {
            Text = "Master — rotate through sprites found but not yet mastered",
            Font = OSWTheme.Fn,
            ForeColor = OSWTheme.CTxt,
            AutoSize = true,
            Checked = masterMode,
            Margin = new Padding(0, 4, 24, 4)
        };
        flow.Controls.Add(radioGoalFind);
        flow.Controls.Add(radioGoalMaster);
        panel.Controls.Add(flow);
        return panel;
    }

    // ================================================================
    // SEASON FILTER 
    // ================================================================
    private Control BuildSeasonFilterSection()
    {
        var panel = SectionPanel("Seasons to feature on the hunt overlay");
        var flow = new FlowLayoutPanel
        {
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Padding = new Padding(4)
        };
        bool nothingConfiguredYet = workingSettings.EnabledSeasonIds == null;
        foreach (var seasonId in OrderedSeasonIds())
        {
            bool isChecked = nothingConfiguredYet || workingSettings.EnabledSeasonIds.Contains(seasonId);
            var cb = new CheckBox
            {
                Text = SeasonLabel(catalog.Seasons[seasonId]),
                Font = OSWTheme.Fn,
                AutoSize = true,
                ForeColor = OSWTheme.CTxt,
                Checked = isChecked,
                Margin = new Padding(0, 4, 20, 4)
            };
            seasonCheckboxes[seasonId] = cb;
            flow.Controls.Add(cb);
        }

        panel.Controls.Add(flow);
        return panel;
    }

    // NEW: shows "(ended)" on seasons whose sprites can't be obtained any more.
    private static string SeasonLabel(SeasonData season) => SpriteTrackerStore.IsSeasonEnded(season) ? season.DisplayName + " (ended)" : season.DisplayName;
    private List<string> OrderedSeasonIds() => catalog.Seasons.Keys.OrderBy(id => catalog.Seasons[id].DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
    // ================================================================
    // PER-SEASON TABS 
    // ================================================================
    private Control BuildSeasonTabs()
    {
        var tabs = new TabControl
        {
            Dock = DockStyle.Fill,
            Font = OSWTheme.Fn
        };
        foreach (var seasonId in OrderedSeasonIds())
        {
            var season = catalog.Seasons[seasonId];
            var page = new TabPage(SeasonLabel(season))
            {
                BackColor = OSWTheme.CBg
            };
            var rows = new List<VariantRowViewModel>();
            foreach (var spriteEntry in season.Sprites.OrderBy(s => s.Key, StringComparer.OrdinalIgnoreCase))
            {
                foreach (var variantEntry in spriteEntry.Value.Variants)
                {
                    if (!variantEntry.Value.Available)
                        continue; // nothing to edit for a combo that doesn't exist
                    rows.Add(new VariantRowViewModel { SpriteName = spriteEntry.Key, VariantName = variantEntry.Key, Rarity = variantEntry.Value.Rarity ?? "", Target = variantEntry.Value });
                }
            }

            page.Controls.Add(BuildVariantGrid(rows));
            tabs.TabPages.Add(page);
        }

        return tabs;
    }

    private DataGridView BuildVariantGrid(List<VariantRowViewModel> rows)
    {
        var grid = new DataGridView
        {
            Dock = DockStyle.Fill,
            AllowUserToAddRows = false,
            AllowUserToResizeRows = false,
            AutoGenerateColumns = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            BorderStyle = BorderStyle.None,
            RowHeadersVisible = false,
            SelectionMode = DataGridViewSelectionMode.CellSelect,
            EditMode = DataGridViewEditMode.EditOnKeystrokeOrF2,
            Font = OSWTheme.Fn
        };
        grid.EnableHeadersVisualStyles = false;
        grid.ColumnHeadersDefaultCellStyle.BackColor = OSWTheme.CPnl;
        grid.ColumnHeadersDefaultCellStyle.ForeColor = OSWTheme.CTxt;
        grid.ColumnHeadersDefaultCellStyle.Font = OSWTheme.FnB;
        grid.BackgroundColor = OSWTheme.CBg;
        grid.DefaultCellStyle.BackColor = OSWTheme.CIn;
        grid.DefaultCellStyle.ForeColor = OSWTheme.CTxt;
        grid.AlternatingRowsDefaultCellStyle.BackColor = OSWTheme.CBg;
        grid.AlternatingRowsDefaultCellStyle.ForeColor = OSWTheme.CTxt;
        grid.DefaultCellStyle.SelectionBackColor = OSWTheme.CAcc;
        grid.DefaultCellStyle.SelectionForeColor = OSWTheme.CTxt;
        grid.GridColor = OSWTheme.CDiv;
        grid.RowTemplate.Height = 26;
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Sprite", DataPropertyName = "SpriteName", ReadOnly = true, FillWeight = 30 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Variant", DataPropertyName = "VariantName", ReadOnly = true, FillWeight = 25 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Rarity", DataPropertyName = "Rarity", ReadOnly = true, FillWeight = 20 });
        var statusCol = new DataGridViewComboBoxColumn
        {
            HeaderText = "Status",
            DataPropertyName = "Status",
            DisplayStyle = DataGridViewComboBoxDisplayStyle.DropDownButton,
            FlatStyle = FlatStyle.Flat,
            FillWeight = 25
        };
        statusCol.Items.AddRange("Not Found", "Found", "Mastered");
        grid.Columns.Add(statusCol);
        var source = new BindingSource
        {
            DataSource = rows
        };
        grid.DataSource = source;
        // Commit combo box edits immediately, same pattern used for
        // the Pack column in Social Rotator's settings grid.
        grid.CurrentCellDirtyStateChanged += (s, e) =>
        {
            if (grid.IsCurrentCellDirty)
                grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        grid.DataError += (s, e) =>
        {
            e.ThrowException = false;
        };
        return grid;
    }

    // ================================================================
    // HELPERS
    // ================================================================
    private Button MakeBtn(string text, Action onClick, bool primary)
    {
        var b = new Button
        {
            Text = text,
            AutoSize = true,
            FlatStyle = FlatStyle.Flat,
            Font = OSWTheme.FnB,
            BackColor = primary ? OSWTheme.CAcc : OSWTheme.CPnl,
            ForeColor = OSWTheme.CTxt,
            Margin = new Padding(8, 0, 0, 0)
        };
        b.FlatAppearance.BorderColor = primary ? OSWTheme.CAccHov : OSWTheme.CDivLight;
        // Save is the primary action — gets the accent hover/press
        // states OSWTheme defines specifically for that role.
        if (primary)
        {
            b.MouseEnter += (s, e) => b.BackColor = OSWTheme.CAccHov;
            b.MouseLeave += (s, e) => b.BackColor = OSWTheme.CAcc;
            b.MouseDown += (s, e) => b.BackColor = OSWTheme.CAccPrs;
            b.MouseUp += (s, e) => b.BackColor = OSWTheme.CAccHov;
        }

        b.Click += (s, e) => onClick();
        return b;
    }

    private Panel SectionPanel(string title)
    {
        var wrap = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            ColumnCount = 1,
            BackColor = OSWTheme.CPnl,
            Margin = new Padding(0, 0, 0, 12),
            Padding = new Padding(12),
            GrowStyle = TableLayoutPanelGrowStyle.AddRows
        };
        wrap.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        var titleLbl = new Label
        {
            Text = title,
            ForeColor = OSWTheme.CTxt,
            BackColor = Color.Transparent,
            Font = OSWTheme.FnSec,
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 8),
            Anchor = AnchorStyles.Left
        };
        wrap.Controls.Add(titleLbl, 0, 0);
        return wrap;
    }

    // ================================================================
    // SAVE
    // ================================================================
    private void SaveAndClose()
    {
        ResultCatalog = catalog;
        workingSettings.HuntGoal = radioGoalMaster.Checked ? "master" : "find";
        workingSettings.EnabledSeasonIds = seasonCheckboxes.Where(kv => kv.Value.Checked).Select(kv => kv.Key).ToList();
        ResultSettings = workingSettings;
        DialogResult = DialogResult.OK;
    }
}
