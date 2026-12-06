// SpriteCatalogRules.cs
//
// Naming rules shared by every path that turns a CSV row into part of
// the catalog — personal import (SpriteCatalogImporter) and master
// sync (SpriteCatalogSync). Pulled out on its own so the two paths
// can't quietly drift out of sync with each other (e.g. one importer
// getting a slug-override fix the other doesn't).
//
// These are the exact same rules validated against the real CSVs and
// the sprite image repo in the original Python importer (180/180
// matched after the repo cleanup).
//
// TARGET: .NET Framework 4.8.1 / C# 7.3.

using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace OSUPhoenix.SpriteTracker
{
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
            { "Infinte", "infinite" },
            { "Out of Time", "outoftime" }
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
            { "Bounty", "Bounty Hunter" },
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
}
