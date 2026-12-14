using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace PCL.Core.App.Plugins;

// Only the plugin subsystem shares Nex's code. Its settings are kept in the
// Blending data directory without starting Nex's application lifecycle.
internal static class BlendingPluginSettings
{
    private sealed record Preferences
    {
        public List<string> EnabledStates { get; init; } = [];
        public List<string> TrustedGitHubLogins { get; init; } = [];
        public List<string> ManifestSubscriptions { get; init; } = [];
    }

    private static readonly object Gate = new();
    private static string FilePath => Path.Combine(Paths.PluginTrust, "preferences.config");
    private static Preferences Read() =>
        File.Exists(FilePath) ? JsonSerializer.Deserialize<Preferences>(File.ReadAllText(FilePath)) ?? new() : new();

    private static T Get<T>(Func<Preferences, T> get)
    {
        lock (Gate) return get(Read());
    }

    private static void Set(Func<Preferences, Preferences> update)
    {
        lock (Gate)
        {
            Directory.CreateDirectory(Paths.PluginTrust);
            var path = FilePath;
            var temporary = path + ".tmp";
            try
            {
                File.WriteAllText(temporary, JsonSerializer.Serialize(update(Read())));
                File.Move(temporary, path, overwrite: true);
            }
            finally { File.Delete(temporary); }
        }
    }

    public static List<string> EnabledStates
    {
        get => Get(p => p.EnabledStates);
        set => Set(p => p with { EnabledStates = value });
    }

    public static List<string> TrustedGitHubLogins
    {
        get => Get(p => p.TrustedGitHubLogins);
        set => Set(p => p with { TrustedGitHubLogins = value });
    }

    public static List<string> ManifestSubscriptions
    {
        get => Get(p => p.ManifestSubscriptions);
        set => Set(p => p with { ManifestSubscriptions = value });
    }

    public static bool AutoUpdate => false;
    public static bool ShowArchivedRepositories => false;
    public static bool ShowDisabledRepositories => false;
    public static bool ShowForkRepositories => false;
    public static string GitHubToken => "";
}
