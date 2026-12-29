using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Minkyu.Mods;

internal sealed record Setting(string Key, string Section, string Label, object Default, int Minimum = 0, int Maximum = 100, string[] Choices = null, string Description = null)
{
    internal bool IsToggle => Default is bool;
    internal bool IsText => Default is string && Choices == null;
    internal JToken Validate(JToken value)
    {
        if (Default is bool && value.Type == JTokenType.Boolean) return value;
        if (Default is int && value.Type == JTokenType.Integer)
        {
            var number = value.Value<long>();
            return new JValue(Math.Clamp(number, Minimum, Maximum));
        }
        if (Default is string && value.Type == JTokenType.String)
        {
            var text = value.Value<string>();
            if (text.Length <= 512 && (Choices == null || Choices.Contains(text))) return value;
        }
        return JToken.FromObject(Default);
    }
}

internal sealed class ModSettings
{
    internal static readonly Setting[] Definitions = new Setting[]
    {
        new("Info.Enabled", "Info+", "Enable Info+", false, Description: "Show a live in-game HUD overlay with accuracy, judgements, note count, and personal best comparison while playing."),
        new("Info.Chart", "Info+", "Song and chart info", true, Description: "Display the current song title, difficulty label, and level in Compact layout."),
        new("Info.Accuracy", "Info+", "Accuracy and rank", true, Description: "Display your live accuracy percentage and current rank (S / A / B / ...) in Compact layout."),
        new("Info.Judgements", "Info+", "Miss, Great, Early and Late", true, Description: "Display live Miss, Great, Early, and Late counters while playing."),
        new("Info.Notes", "Info+", "Hit and total notes", true, Description: "Show how many notes you have hit out of the total notes in the chart."),
        new("Info.Best", "Info+", "Personal best and score gap", true, Description: "Compare your current run against your saved Personal Best (PB) score and accuracy."),
        new("Info.Speed", "Info+", "Sky and ground speed", false, Description: "Display the note scroll speed for the upper (sky) and lower (ground) lanes."),
        new("Info.Clock", "Info+", "Clock", false, Description: "Display the current local time on screen during gameplay."),
        new("Info.Layout", "Info+", "Layout", "Info+", Choices: new[] { "Info+", "Compact" }, Description: "Info+: places customizable stat blocks around the screen (configure each area in 'Info+ display').\nCompact: shows a single clean text block in one corner."),
        new("Info.EarlyLate", "Info+", "Early and Late", "Only during AP", Choices: new[] { "Only during AP", "Always" }, Description: "Only during AP: shows Early/Late counts while you still have 100% Perfect (AP), then switches to Miss/Great.\nAlways: always displays Early and Late counts."),
        new("Info.AccuracyMode", "Info+", "Accuracy", "From 100%", Choices: new[] { "From 100%", "Real-time" }, Description: "From 100%: starts at 100% and subtracts from misses/greats (matches Muse Dash final accuracy).\nReal-time: calculates accuracy from notes hit so far."),
        new("Info.BestCriteria", "Info+", "Personal best", "Highest accuracy", Choices: new[] { "Highest accuracy", "Highest score" }, Description: "Choose whether your Personal Best (PB) is updated when you beat your highest accuracy or highest score."),
        new("Info.ReplaceResultMisses", "Info+", "Use Info+ misses on results", false, Description: "Show Info+'s tracked miss count on the post-song victory screen instead of the default count."),
        new("Info.Position", "Info+ display", "Position", "Upper left", Choices: new[] { "Upper left", "Upper right", "Lower left", "Lower right" }, Description: "Choose which corner of the screen displays the Compact Info+ block."),
        new("Info.Size", "Info+ display", "Text size", 26, 16, 48, Description: "Adjust the font size of the Compact Info+ overlay (16 to 48)."),
        new("Info.Color", "Info+ display", "Text color", "White", Choices: new[] { "White", "Pink", "Yellow", "Cyan" }, Description: "Choose the text color of the Compact Info+ overlay."),
        new("Info.Outline", "Info+ display", "Text outline", true, Description: "Add a dark outline behind Info+ text so it stays readable over bright backgrounds."),
        new("Info.Format", "Info+ display", "Custom text", "", Description: "Optional custom template for Compact layout. Leave empty for default.\nPlaceholders: {overview}, {acc}, {rank}, {stats}, {song}, {level}, {diff}, {hit}, {total}, {scoreGap}, {accGap}, {pbScore}, {pbAcc}, {skySpeed}, {groundSpeed}, {time}."),
        new("Characters.Enabled", "Scoreboard Characters", "Enable Scoreboard Characters", false, Description: "Show the character and elfin icons used by top players on the song leaderboard."),
        new("Characters.Elfin", "Scoreboard Characters", "Show elfin", true, Description: "Include each leaderboard player's elfin icon next to their character."),
        new("Characters.Self", "Scoreboard Characters", "Show your character", true, Description: "Show your own character and elfin icon on your leaderboard entry."),
        new("Characters.Equip", "Scoreboard Characters", "Tap to equip owned characters", false, Description: "Tap a player's character/elfin on the leaderboard to quickly equip it if you own it."),
        new("Characters.Size", "Scoreboard Characters", "Icon size", 36, 24, 38, Description: "Adjust the size of character/elfin icons on the leaderboard (24 to 38)."),
        new("Rank.Enabled", "Rank Preview", "Enable Rank Preview", false, Description: "Preview your estimated leaderboard rank on the post-song victory screen."),
        new("Rank.Certainty", "Rank Preview", "Mark incomplete rankings", true, Description: "Add a marker when the cached leaderboard does not cover all scores."),
        new("Rank.Decoration", "Rank Preview", "Highlight high ranks", true, Description: "Apply highlight styling for top leaderboard ranks."),
        new("Rank.Size", "Rank Preview", "Text size", 60, 20, 80, Description: "Adjust the font size of the Rank Preview text on the victory screen."),
        new("Online.Enabled", "Leaderboards", "Custom-map leaderboards (MDMC)", false, Description: "Fetch online leaderboards for custom songs from mdmc.moe (read-only HTTPS; does not upload scores)."),
        new("Media.Dialogue", "Custom songs", "Chart dialogue", true, Description: "Show custom story/dialogue overlays (.talk files) included with custom charts."),
        new("Media.Video", "Custom songs", "Background videos", true, Description: "Play Cinema background videos bundled inside custom charts during gameplay."),
        new("Performance.LowSpec", "Performance", "Low-spec mode", false, Description: "Optimize FPS and RAM for older/low-RAM devices by disabling Cinema background videos, heavy battle particles, MSAA/shadows, and aggressively trimming cover cache during battle. Does not change notes, timing, or audio."),
        new("Performance.DisableDialogue", "Performance", "Hide chart dialogue in Low-spec", true, Description: "When Low-spec mode is ON, also skip heavy custom chart dialogues (such as Override) to save extra RAM and load time. Has no effect when Low-spec mode is OFF."),
        new("Effects.Enabled", "SelectiveEffects", "Enable SelectiveEffects", false, Description: "Master toggle for selectively hiding battle visuals, particles, stage elements, or UI overlays."),
        new("Effects.All", "SelectiveEffects", "Hide battle effects", false, Description: "Hide all spawned battle visual effects (hits, particles, judgements) at once."),
        new("Effects.Fever", "Fever", "Hide all fever visuals", false),
        new("Effects.FeverBackground", "Fever", "Hide fever background", false),
        new("Effects.FeverStars", "Fever", "Hide fever stars", false),
        new("Effects.FeverTransition", "Fever", "Hide fever ending transition", false),
        new("Effects.Judgement", "Judgements", "Hide all judgements", false),
        new("Effects.Perfect", "Judgements", "Hide Perfect", false),
        new("Effects.TruePerfect", "Judgements", "Hide Perfect without Early or Late", false),
        new("Effects.Great", "Judgements", "Hide Great", false),
        new("Effects.Pass", "Judgements", "Hide Pass", false),
        new("Effects.JudgementSize", "Judgements", "Judgement size (%)", 100, 0, 100),
        new("Effects.HitAnimation", "Hit effects", "Hide enemy defeat animation", false),
        new("Effects.Hit", "Hit effects", "Hide hit effects", false),
        new("Effects.GirlHit", "Hit effects", "Hide character attack effects", false),
        new("Effects.Stars", "Hit effects", "Hide attack star particles", false),
        new("Effects.Hold", "Hit effects", "Hide hold effects", false),
        new("Effects.Music", "Other effects", "Hide music-note effects", false),
        new("Effects.Heart", "Other effects", "Hide heart effects", false),
        new("Effects.Boss", "Other effects", "Hide boss effects", false),
        new("Effects.Dust", "Other effects", "Hide landing dust", false),
        new("Effects.Hurt", "Other effects", "Hide damage text", false),
        new("Effects.Elfin", "Other effects", "Hide elfin effects", false),
        new("Effects.Background", "Stage", "Hide stage background", false),
        new("Effects.FloorOnly", "Stage", "Show only the floor", false),
        new("Effects.HitPoints", "Stage", "Hide hit-point circles", false),
        new("Effects.Girl", "Characters", "Hide character", false),
        new("Effects.HideElfin", "Characters", "Hide elfin", false),
        new("Effects.Health", "Interface", "Hide health and fever bars", false),
        new("Effects.Score", "Interface", "Hide score", false),
        new("Effects.Combo", "Interface", "Hide combo", false),
        new("Effects.Pause", "Interface", "Hide pause icon", false),
        new("Effects.Progress", "Interface", "Hide progress bar", false)
    }.Concat(InfoFields.Settings()).ToArray();

    private static readonly Dictionary<string, Setting> ByKey = Definitions.ToDictionary(s => s.Key, StringComparer.Ordinal);
    private static readonly Dictionary<string, JToken> Defaults = Definitions.ToDictionary(s => s.Key, s => JToken.FromObject(s.Default), StringComparer.Ordinal);
    private readonly string path;
    private JObject values = new();
    private readonly Dictionary<string, bool> boolCache = new(StringComparer.Ordinal);
    internal event Action Changed;
    internal ModSettings(string path)
    {
        this.path = path;
        if (File.Exists(path))
        {
            if (new FileInfo(path).Length > 128 * 1024) throw new InvalidDataException("Settings file is too large");
            using var input = File.OpenText(path);
            using var reader = new JsonTextReader(input) { MaxDepth = 4, DateParseHandling = DateParseHandling.None };
            var loaded = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            if (reader.Read()) throw new InvalidDataException("Unexpected content after settings");
            foreach (var setting in Definitions)
                if (loaded[setting.Key] is JToken value) values[setting.Key] = setting.Validate(value);
        }
        RebuildBoolCache();
    }
    private void RebuildBoolCache()
    {
        boolCache.Clear();
        foreach (var setting in Definitions)
            if (setting.IsToggle)
                boolCache[setting.Key] = (values[setting.Key] ?? Defaults[setting.Key]).Value<bool>();
    }
    internal bool GetBool(string key) => boolCache.TryGetValue(key, out var cached) ? cached : Get<bool>(key);
    internal T Get<T>(string key)
    {
        return (values[key] ?? Defaults[key]).Value<T>();
    }
    internal void Set(string key, JToken value)
    {
        var setting = ByKey[key];
        var validated = setting.Validate(value);
        if (JToken.DeepEquals(values[key] ?? Defaults[key], validated)) return;
        var updated = (JObject)values.DeepClone();
        updated[key] = validated;
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        Directory.CreateDirectory(directory);
        var pending = path + ".pending";
        try
        {
            using (var file = new FileStream(pending, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                var bytes = System.Text.Encoding.UTF8.GetBytes(updated.ToString(Formatting.Indented));
                file.Write(bytes);
                file.Flush(true);
            }
            File.Move(pending, path, true);
            values = updated;
            if (setting.IsToggle)
                boolCache[key] = validated.Value<bool>();
        }
        finally { if (File.Exists(pending)) File.Delete(pending); }
        Changed?.Invoke();
    }
}
