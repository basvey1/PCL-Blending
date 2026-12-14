using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.Win32;
using Newtonsoft.Json.Linq;
using PCLCS;

// Production schema/engine/crypto through controlled storage-boundary fixtures.
// No real Registry paths, launcher startup, login requests or user data are used.
// Windows release/audit scripts separately verify actual old-name adapters and IO.
internal static class LegacySettingsTests {
    internal static IEnumerable<(string Name, Action Run)> Cases() {
        yield return ("settings schema keeps all LF keys and old default types", Definitions);
        yield return ("settings DES retains independently computed LF wire-format vectors", DesWireFormat);
        yield return ("settings saves before callbacks and caches only ordinary values", CacheAndCallbackOrder);
        yield return ("unreadable account settings warn once per failure and recover external writes", DecryptionWarning);
        yield return ("settings instance scopes remain exact path keys", InstanceScopes);
        yield return ("settings account writes preserve snapshots after deletion failure", AccountRollback);
        yield return ("settings account cancellation precedes all persistence", AccountCancellation);
        yield return ("settings account marker is last and marker failure restores every original kind", MarkerRollback);
        yield return ("settings migration retains corrupt groups and merges only validated accounts", MigrationGroups);
        yield return ("settings Microsoft upgrade preserves explicit V2 logout and corrupt originals", LegacyMicrosoftUpgrade);
        yield return ("PCL Microsoft detection leaves source untouched and exposes credentials only on explicit read", OfficialMicrosoftSession);
        yield return ("settings preferences respect explicit empty PCL values and rollback", PreferenceRollback);
    }
    private static void OfficialMicrosoftSession() {
        var fixture = new Fixture(accountKeys: _ => ["synthetic-device"]);
        var uuid = Guid.Parse("7c95be07-557f-431e-a3d8-7d9a2579d297");
#pragma warning disable CA1416 // Synthetic store uses RegistryValueKind metadata only.
        void Seed(string key, string value) => fixture.Pcl.Values[key] =
            (LegacySettingsCrypto.Encrypt(value, "PCLsynthetic-device"), RegistryValueKind.String);
        fixture.Pcl.Values["Identify"] = ("synthetic-seed", RegistryValueKind.String);
#pragma warning restore CA1416
        Equal<PclMicrosoftSession?>(null, fixture.Engine.ReadOfficialMicrosoftSession());
        Seed("CacheMsName", "SyntheticPlayer");
        Seed("CacheMsUuid", uuid.ToString("N"));
        Seed("CacheMsAccess", "synthetic-access");
        Seed("CacheMsOAuthRefresh", "synthetic-refresh");
        var preview = fixture.Engine.ReadOfficialMicrosoftSession()!;
        Equal("SyntheticPlayer", preview.Name);
        Equal(uuid, preview.Uuid);
        Equal<string?>(null, preview.AccessToken);
        Equal<string?>(null, preview.RefreshToken);
        var accepted = fixture.Engine.ReadOfficialMicrosoftSession(includeCredentials: true)!;
        Equal("synthetic-access", accepted.AccessToken);
        Equal("synthetic-refresh", accepted.RefreshToken);
        Seed("CacheMsV2Access", "");
        Equal<PclMicrosoftSession?>(null, fixture.Engine.ReadOfficialMicrosoftSession());
        Seed("CacheMsV2Name", "SyntheticPlayer");
        Seed("CacheMsV2Uuid", uuid.ToString("N"));
        Seed("CacheMsV2OAuthRefresh", "synthetic-current-refresh");
        Seed("CacheMsV2Expires", "2000000000");
        var current = fixture.Engine.ReadOfficialMicrosoftSession(includeCredentials: true)!;
        Equal("synthetic-current-refresh", current.RefreshToken);
        Equal(2_000_000_000L, current.ExpiresAt);
        Equal(0, fixture.Pcl.Writes.Count);
    }
    private static void Definitions() {
        var fixture = new Fixture();
        // Notes use a version dismissal. Project favorites own their global JSON store;
        // the obsolete per-file favorite key is deliberately absent from active settings.
        // Base entries and the workbench's own copies of the personalisation settings.
        Equal(250 + ShellScopedSettings.Keys.Count, fixture.Entries.Count);
        Equal(false, fixture.Entries["UiSkipWindowAnimations"].DefaultValue);
        Equal(false, ShellScopedSettings.IsScoped("UiSkipWindowAnimations"));
        Equal(false, fixture.Entries.ContainsKey("UiLauncherLogo"));
        Equal(false, fixture.Entries.ContainsKey("GlassUiLauncherLogo"));
        Equal(false, fixture.Entries["UiHiddenFunctionHidden"].DefaultValue);
        Equal(false, fixture.Entries["LaunchShowLog"].DefaultValue);
        Equal(false, fixture.Entries["LaunchLogWrap"].DefaultValue);
        Equal(true, fixture.Entries["LaunchLogAutoScroll"].DefaultValue);
        foreach (string key in ShellScopedSettings.Keys) {
            Equal(fixture.Entries[key].DefaultValue, fixture.Entries[ShellScopedSettings.WorkbenchKey(key)].DefaultValue);
            Equal(fixture.Entries[key].Source, fixture.Entries[ShellScopedSettings.WorkbenchKey(key)].Source);
        }
        Equal("wallpaper", fixture.Entries["UiMusicVisualizerColor"].DefaultValue);
        Equal(false, fixture.Entries["UiPerformanceMode"].DefaultValue);
        Equal(LegacySettingSource.Normal, fixture.Entries["UiPerformanceMode"].Source);
        Equal(15, fixture.Entries["ToolDownloadResourcePageSize"].DefaultValue);
        Equal(30, fixture.Entries["ToolLocalModPageSize"].DefaultValue);
        Equal(true, fixture.Entries["ToolLauncherUpdateAutoCheck"].DefaultValue);
        Equal(1, fixture.Entries["UiShellStyle"].DefaultValue);
        Equal(true, fixture.Entries["UiShowModUpdateBanner"].DefaultValue);
        Equal("", fixture.Entries["UiGlassWallpaperPath"].DefaultValue);
        Equal("", fixture.Entries["UiGlassSidebarCustomColors"].DefaultValue);
        Equal(LegacySettingSource.Registry, fixture.Entries["UiGlassSidebarCustomColors"].Source);
        Equal(true, fixture.Entries["UiMusicVisualizerEnabled"].DefaultValue);
        Equal(typeof(bool), fixture.Entries["UiMusicVisualizerEnabled"].Type);
        Equal(LegacySettingSource.Normal, fixture.Entries["UiMusicVisualizerEnabled"].Source);
        Equal(0, fixture.Entries["UiMusicVisualizerStyle"].DefaultValue);
        Equal(typeof(int), fixture.Entries["UiMusicVisualizerStyle"].Type);
        Equal(LegacySettingSource.Normal, fixture.Entries["UiMusicVisualizerStyle"].Source);
        foreach (string key in new[] { "CacheAuthCredentialServer", "LfSkinSites", "LfSkinSiteSelection" }) {
            Equal("", fixture.Entries[key].DefaultValue);
            Equal(typeof(string), fixture.Entries[key].Type);
            Equal(LegacySettingSource.Registry, fixture.Entries[key].Source);
            Equal(true, fixture.Entries[key].Encrypted);
        }
        Equal(0, fixture.Entries["LfSkinSiteActive"].DefaultValue);
        Equal(typeof(int), fixture.Entries["LfSkinSiteActive"].Type);
        Equal(LegacySettingSource.Registry, fixture.Entries["LfSkinSiteActive"].Source);
        Equal(false, fixture.Entries["LfSkinSiteActive"].Encrypted);
        Equal(true, fixture.Entries["LaunchEnvironmentHistoryAutoEnabled"].DefaultValue);
        Equal(true, fixture.Entries["VersionEnvironmentHistoryAutoEnabled"].DefaultValue);
        Equal(false, fixture.Entries["LaunchWorldBackupKeepAll"].DefaultValue);
        Equal(false, fixture.Entries["VersionWorldBackupKeepAll"].DefaultValue);
        Equal(5, fixture.Entries["LaunchWorldBackupRetention"].DefaultValue);
        Equal(false, fixture.Entries["LaunchEnvironmentHistoryAutoCleanup"].DefaultValue);
        Equal(10, fixture.Entries["LaunchEnvironmentHistoryRetention"].DefaultValue);
        foreach (string key in new[] { "VersionWorldBackupMode", "VersionEnvironmentHistoryMode" }) {
            Equal(-1, fixture.Entries[key].DefaultValue);
            Equal(typeof(int), fixture.Entries[key].Type);
            Equal(LegacySettingSource.Instance, fixture.Entries[key].Source);
        }
        foreach (string key in new[] { "LaunchWorldBackupAutoEnabled", "ToolDownloadModCompatibility", "ToolDownloadModDependencies" }) {
            Equal(true, fixture.Entries[key].DefaultValue);
            Equal(typeof(bool), fixture.Entries[key].Type);
            Equal(LegacySettingSource.Normal, fixture.Entries[key].Source);
        }
        var skipDependencyConfirmation = fixture.Entries["ToolDownloadModDependenciesSkipConfirmation"];
        Equal(false, skipDependencyConfirmation.DefaultValue);
        Equal(typeof(bool), skipDependencyConfirmation.Type);
        Equal(LegacySettingSource.Normal, skipDependencyConfirmation.Source);
        Equal(false, fixture.Entries["UiLaunchMoreSettings"].DefaultValue);
        Equal(typeof(bool), fixture.Entries["UiLaunchMoreSettings"].Type);
        Equal("[]", fixture.Entries["LaunchPersonalOptionsExcluded"].DefaultValue);
        Equal(typeof(string), fixture.Entries["LaunchPersonalOptionsExcluded"].Type);
        Equal(true, fixture.Entries["LaunchPersonalOptionsCapture"].DefaultValue);
        Equal(typeof(bool), fixture.Entries["LaunchPersonalOptionsCapture"].Type);
        Equal("", fixture.Entries[LegacyUpdateLogPrompt.Key].DefaultValue);
        Equal(typeof(string), fixture.Entries[LegacyUpdateLogPrompt.Key].Type);
        Equal(LegacySettingSource.Normal, fixture.Entries[LegacyUpdateLogPrompt.Key].Source);
        Equal(false, fixture.Entries.ContainsKey("SystemUpdateLogPrompt"));
        Equal(false, fixture.Entries.ContainsKey("UiModFavorite"));
        Equal(false, fixture.Entries["UiHiddenPageFavorites"].DefaultValue);
        Equal(typeof(bool), fixture.Entries["UiHiddenPageFavorites"].Type);
        Equal(LegacySettingSource.Normal, fixture.Entries["UiHiddenPageFavorites"].Source);
        foreach (string key in new[] { "ToolLauncherUpdateSource", "ToolLauncherUpdateChannel" }) {
            Equal(0, fixture.Entries[key].DefaultValue);
            Equal(typeof(int), fixture.Entries[key].Type);
            Equal(LegacySettingSource.Normal, fixture.Entries[key].Source);
        }
        Equal(1, fixture.Entries["UiLauncherColorMode"].DefaultValue);
        Equal(typeof(int), fixture.Entries["UiLauncherColorMode"].Type);
        Equal(LegacySettingSource.Normal, fixture.Entries["UiLauncherColorMode"].Source);
        Equal(850, fixture.Entries["UiPanelOpacity"].DefaultValue);
        Equal(typeof(int), fixture.Entries["UiPanelOpacity"].Type);
        Equal(LegacySettingSource.Normal, fixture.Entries["UiPanelOpacity"].Source);
        Equal(typeof(LoginKind), fixture.Entries["LoginType"].Type);
        Equal(typeof(long), fixture.Entries["CacheMsV2Expires"].Type);
        Equal(LegacySettingSource.Instance, fixture.Entries["VersionWorldBackupRetention"].Source);
        Equal(LfRegistryStorage.Folder, fixture.Engine.RegistryFolderFor(fixture.Entries["LoginMsJson"]));
        Equal("PCL", fixture.Engine.RegistryFolderFor(fixture.Entries["LaunchFolders"]));
        Equal(LfRegistryStorage.Folder, fixture.Engine.RegistryFolderFor(fixture.Entries["ToolLauncherUpdateIgnoredTag"]));
        Equal("LivingPCL", fixture.Engine.RegistryFolderFor(fixture.Entries["UiLauncherThemeHide"]));
        Equal(LegacySettingSource.Normal, fixture.Entries["WindowWidth"].Source);
        Equal(225, fixture.Entries["UiLauncherHue"].DefaultValue);
        Equal(748, fixture.Entries["UiBackgroundOpacity"].DefaultValue);
        Equal(true, fixture.Entries["LoginMsJson"].Encrypted);
        Equal(false, fixture.Entries["CacheMsV2Migrated"].Encrypted);
    }
    private static void DesWireFormat() {
        // Independent OpenSSL 3 DES-CBC/PKCS7 output, using the literal LF IV
        // UTF8("95168702") and old key bytes. These are fixed input/output
        // fixtures, not encryption generated by the production method under test.
        // null key: ASCII "@;$ Abv2". Empty key: stable hash 12218072394304329258 -> "12218072".
        // "PCLsynthetic-device": stable hash 11822917189041074307 -> "11822917".
        (string Plain, string? Key, string Cipher)[] vectors = [
            ("", null, "Z2rkugz11VI="),
            ("synthetic-user", null, "easpyrFDg8NjmwbSatOV+g=="),
            ("synthetic-user", "", "yVKVR2ckWDXyfsNYInb5MQ=="),
            ("{\"fixture\":\"非真实账号\",\"empty\":\"\"}", "PCLsynthetic-device", "U3h0tfLTk5jVI51OcO6CLWlEmQLUs/4kX0EOL0l6KuBKJ0jt5HEudtHi/lecGoib")
        ];
        CultureInfo original = CultureInfo.CurrentCulture;
        try {
            foreach (string culture in new[] { "en-US", "fr-FR" }) {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
                foreach ((string plain, string? key, string cipher) in vectors) {
                    Equal(cipher, LegacySettingsCrypto.Encrypt(plain, key));
                    Equal(plain, LegacySettingsCrypto.Decrypt(cipher, key));
                }
            }
        } finally { CultureInfo.CurrentCulture = original; }
        Throws<FormatException>(() => LegacySettingsCrypto.Decrypt("*invalid-base64*", "PCLsynthetic-device"));
    }
    private static void CacheAndCallbackOrder() {
        var fixture = new Fixture();
        fixture.Entries["WindowWidth"].OnChanged = value => {
            Equal("1000", fixture.Ini[("Setup", "WindowWidth")]);
            Equal(1000, value);
            fixture.Events.Add("changed");
        };
        Equal(1005, fixture.Engine.Get("WindowWidth"));
        Equal(634, fixture.Engine.Get("WindowHeight"));
        fixture.Engine.Set("WindowWidth", "1000");
        Sequence(new[] { "save:WindowWidth", "changed" }, fixture.Events);
        fixture.Ini[("Setup", "WindowWidth")] = "1200";
        Equal(1000, fixture.Engine.Get("WindowWidth"));
        string first = LegacySettingsCrypto.Encrypt("Alpha", "PCLsynthetic-device");
        string second = LegacySettingsCrypto.Encrypt("Beta", "PCLsynthetic-device");
        Equal("Alpha", fixture.Engine.GetCore("LoginLegacyName", null, _ => first));
        Equal("Beta", fixture.Engine.GetCore("LoginLegacyName", null, _ => second));
        Throws<InvalidOperationException>(() => fixture.Engine.SetSafe("LoginLegacyName", "Name"));
        Throws<KeyNotFoundException>(() => fixture.Engine.SetSafe("missing", "Name"));
        Equal(true, fixture.Engine.Get("UiHiddenSetupLink"));
    }
    private static void DecryptionWarning() {
        var warnings = new List<string>();
        var fixture = new Fixture((_, message, level, toast) => {
            if (level == LegacySettingsLogLevel.WarningLogOnly && !toast) warnings.Add(message);
        });
        const string key = "CacheMsV2OAuthRefresh";
        string stored = "bad-ciphertext";
        object? Read() => fixture.Engine.GetCore(key, null, _ => stored);
        for (int i = 0; i < 12; i++) Equal("", Read());
        Equal(1, warnings.Count);
        Equal("解密设置失败，保留原始密文：" + key, warnings[0]);
        Equal(0, fixture.Pcl.Values.Count);
        stored = LegacySettingsCrypto.Encrypt("fixture-only", "PCLsynthetic-device");
        Equal("fixture-only", Read());
        stored = "another-invalid-value";
        Equal("", Read());
        Equal(2, warnings.Count);
    }
    private static void InstanceScopes() {
        var fixture = new Fixture();
        var first = new Instance("C:\\game\\");
        var second = new Instance("c:\\game\\");
        fixture.Engine.Set("VersionWorldBackupRetention", 7, first);
        Equal(7, fixture.Engine.Get("VersionWorldBackupRetention", first));
        Equal(5, fixture.Engine.Get("VersionWorldBackupRetention", second));
        Equal("7", fixture.Ini[(first.Path + "PCL\\Setup.ini", "VersionWorldBackupRetention")]);
        Throws<NullReferenceException>(() => fixture.Engine.Get("VersionWorldBackupRetention"));
    }
    private static void AccountRollback() {
        var fixture = new Fixture();
        var official = new Store();
        var legacy = new Store();
        // RegistryValueKind is only a kind tag through ILegacySettingsStore here.
        // The actual Registry adapter stays Windows-only; no Registry API is used.
#pragma warning disable CA1416 // Inert RegistryValueKind metadata only.
        official.Values["LoginLegacyName"] = ("old-native", RegistryValueKind.ExpandString);
        legacy.Values["LoginLegacyName"] = ("old-legacy", RegistryValueKind.String);
#pragma warning restore CA1416
        fixture.Entries["LoginLegacyName"].ValueCache[""] = "cached-before";
        var plan = new Plan { CurrentIdentify = "synthetic-device" };
        plan.Values["LoginLegacyName"] = LegacySettingsCrypto.Encrypt("new", "PCLsynthetic-device");
        plan.DeleteLegacy.Add("LoginLegacyName");
        legacy.FailAfterDeleteOnce = "LoginLegacyName";
        Throws<InvalidOperationException>(() => fixture.Engine.ApplyAccountMigration(plan, official, legacy));
#pragma warning disable CA1416 // Inert RegistryValueKind metadata only.
        Equal<object>("old-native", official.Values["LoginLegacyName"].Value);
        Equal(RegistryValueKind.ExpandString, official.Values["LoginLegacyName"].Kind);
        Equal<object>("old-legacy", legacy.Values["LoginLegacyName"].Value);
        Equal(RegistryValueKind.String, legacy.Values["LoginLegacyName"].Kind);
#pragma warning restore CA1416
        Equal("cached-before", fixture.Entries["LoginLegacyName"].ValueCache[""]);
        fixture.Engine.ApplyAccountMigration(plan, official, legacy);
#pragma warning disable CA1416 // Inert RegistryValueKind metadata only.
        Equal(false, legacy.Values.ContainsKey("LoginLegacyName"));
#pragma warning restore CA1416
        Equal(false, fixture.Entries["LoginLegacyName"].ValueCache.ContainsKey(""));
    }
    private static void AccountCancellation() {
        var fixture = new Fixture();
        int canceledCalls = 0;
        var batch = new Dictionary<string, object?> {
            ["CacheMsV2Name"] = "synthetic-user", ["CacheMsV2OAuthRefresh"] = "synthetic-token"
        };
        Throws<OperationCanceledException>(() => fixture.Engine.SaveMicrosoftSession(batch, null, () => { canceledCalls++; return true; }));
        Equal(1, canceledCalls);
#pragma warning disable CA1416 // Inert RegistryValueKind metadata only.
        Equal(0, fixture.Pcl.Values.Count);
#pragma warning restore CA1416
        Equal(0, fixture.OpenCount);
        Throws<OperationCanceledException>(() => fixture.Engine.SaveAccountGroup(batch, () => true));
        Equal(0, fixture.OpenCount);
        fixture.Engine.SaveMicrosoftSession(batch, null);
        Equal("CacheMsV2Migrated_LF", fixture.Pcl.Writes.Last());
        Equal("True", fixture.Pcl.GetValue("CacheMsV2Migrated_LF"));
        string raw = (string)fixture.Pcl.GetValue("LoginMsJson_LF")!;
        Equal("synthetic-token", (string?)JObject.Parse(LegacySettingsCrypto.Decrypt(raw, "PCLsynthetic-device"))["synthetic-user"]);
    }
    private static void MarkerRollback() {
        var fixture = new Fixture();
        string originalName = Encrypt("previous-name");
#pragma warning disable CA1416 // Inert RegistryValueKind metadata only.
        fixture.Pcl.Values["CacheMsV2Name_LF"] = (originalName, RegistryValueKind.ExpandString);
        fixture.Pcl.Values["CacheMsV2Migrated_LF"] = ("False", RegistryValueKind.String);
#pragma warning restore CA1416
        fixture.Entries["CacheMsV2Name"].ValueCache[""] = "old-cached-name";
        fixture.Pcl.FailAfterSetOnce = "CacheMsV2Migrated_LF";
        var batch = new Dictionary<string, object?> {
            // Deliberately enumerate the completion marker first. The production
            // transaction must move it after every account-data write.
            ["CacheMsV2Migrated"] = true,
            ["CacheMsV2Name"] = "new-name",
            ["CacheMsV2OAuthRefresh"] = "synthetic-refresh"
        };
        Throws<InvalidOperationException>(() => fixture.Engine.SaveAccountGroup(batch));
        Sequence(new[] { "CacheMsV2Name_LF", "CacheMsV2OAuthRefresh_LF", "CacheMsV2Migrated_LF" }, fixture.Pcl.WritesBeforeFailure!);
#pragma warning disable CA1416 // Inert RegistryValueKind metadata only.
        Equal(2, fixture.Pcl.Values.Count);
#pragma warning restore CA1416
        Equal(originalName, fixture.Pcl.GetValue("CacheMsV2Name_LF"));
#pragma warning disable CA1416 // Inert RegistryValueKind metadata only.
        Equal(RegistryValueKind.ExpandString, fixture.Pcl.GetValueKind("CacheMsV2Name_LF"));
#pragma warning restore CA1416
        Equal("False", fixture.Pcl.GetValue("CacheMsV2Migrated_LF"));
        Equal("old-cached-name", fixture.Entries["CacheMsV2Name"].ValueCache[""]);
        fixture.Pcl.Writes.Clear();
        fixture.Engine.SaveAccountGroup(batch);
        Equal("CacheMsV2Migrated_LF", fixture.Pcl.Writes.Last());
        Equal(false, fixture.Entries["CacheMsV2Name"].ValueCache.ContainsKey(""));
        Equal("new-name", fixture.Engine.Get("CacheMsV2Name"));
    }
    private static void MigrationGroups() {
        var fixture = new Fixture();
        const string oldIdentify = "old-synthetic-device";
        const string legacyIdentify = "legacy-synthetic-device";
        // The plan consumes logical snapshots: physical _LF selection and exclusion
        // of unattributed private Microsoft records are separately tested through IO.
        var official = new Dictionary<string, string>(StringComparer.Ordinal) {
            ["LoginMsJson"] = Encrypt("{\"Native\":\"native-token\",\"Shared\":\"official-old\"}", oldIdentify),
            ["CacheMsV2Name"] = Encrypt("official-active", oldIdentify),
            ["CacheAuthName"] = Encrypt("official-auth-active", oldIdentify),
            ["CacheAuthAccess"] = Encrypt("official-auth-access", oldIdentify),
            ["LoginLegacyName"] = Encrypt("shared¨Native", oldIdentify)
        };
        var legacy = new Dictionary<string, string>(StringComparer.Ordinal) {
            ["LoginMsJson"] = Encrypt("{\"shared\":\"legacy-new\",\"Local\":\"local-token\"}", legacyIdentify),
            ["CacheMsV2Name"] = Encrypt("must-not-mix", legacyIdentify),
            ["CacheMsV2OAuthRefresh"] = "invalid-ciphertext",
            ["CacheAuthName"] = Encrypt("must-not-mix-auth", legacyIdentify),
            ["CacheAuthAccess"] = "invalid-auth-ciphertext",
            ["LoginLegacyName"] = Encrypt("Alpha¨Shared", legacyIdentify),
            ["UiLauncherThemeHide"] = Encrypt("0|1|2|3|4|7", legacyIdentify)
        };
        Plan plan = fixture.Engine.PlanAccountMigration(official, legacy, new[] { oldIdentify }, new[] { legacyIdentify }, "synthetic-device");
        JObject accounts = JObject.Parse(Decrypt(plan.Values["LoginMsJson"]));
        // main50 deliberately preserves existing LF Microsoft identities/logout;
        // old private client credentials are not merged over this namespace.
        Equal(2, accounts.Count);
        Equal("official-old", (string?)accounts["Shared"]);
        Equal("native-token", (string?)accounts["Native"]);
        Equal<JToken?>(null, accounts["Local"]);
        Equal("official-active", Decrypt(plan.Values["CacheMsV2Name"]));
        Equal(false, plan.Values.ContainsKey("CacheMsV2OAuthRefresh"));
        Equal(false, plan.Values.ContainsKey("CacheAuthName"));
        Equal(false, plan.Values.ContainsKey("CacheAuthAccess"));
        Equal("Alpha¨Shared¨Native", Decrypt(plan.Values["LoginLegacyName"]));
        Sequence(new[] { "LoginLegacyName" }, plan.DeleteLegacy);
        Equal(false, plan.Values.ContainsKey("UiLauncherThemeHide"));
        legacy["LoginMsJson"] = Encrypt("{\"corrupt-shape\":42}", legacyIdentify);
        Plan invalid = fixture.Engine.PlanAccountMigration(official, legacy, new[] { oldIdentify }, new[] { legacyIdentify }, "synthetic-device");
        Equal(false, invalid.DeleteLegacy.Contains("LoginMsJson"));
        Equal("official-old", (string?)JObject.Parse(Decrypt(invalid.Values["LoginMsJson"]))["Shared"]);
        Equal(false, invalid.Values.ContainsKey("CacheAuthName"));
        Equal(false, invalid.DeleteLegacy.Contains("CacheAuthName"));
        Equal(false, invalid.DeleteLegacy.Contains("CacheAuthAccess"));
    }
    private static void LegacyMicrosoftUpgrade() {
        var fixture = new Fixture();
        var raw = new Dictionary<string, string>(StringComparer.Ordinal) {
            ["CacheMsOAuthRefresh"] = Encrypt("old-refresh"), ["CacheMsV2OAuthRefresh"] = ""
        };
        Dictionary<string, string> plan = fixture.Engine.PlanLegacyMicrosoftUpgrade(raw, "synthetic-device");
        Equal(1, plan.Count);
        Equal("True", plan["CacheMsV2Migrated"]);
        raw["CacheMsV2OAuthRefresh"] = "invalid-but-explicit";
        Equal(1, fixture.Engine.PlanLegacyMicrosoftUpgrade(raw, "synthetic-device").Count);
        raw.Remove("CacheMsV2OAuthRefresh");
        plan = fixture.Engine.PlanLegacyMicrosoftUpgrade(raw, "synthetic-device");
        Equal(7, plan.Count);
        Equal("old-refresh", Decrypt(plan["CacheMsV2OAuthRefresh"]));
        Equal("0", Decrypt(plan["CacheMsV2Expires"]));
        Equal("", Decrypt(plan["CacheMsV2ProfileJson"]));
        raw["CacheMsOAuthRefresh"] = "corrupt-old-cipher";
        Equal(0, fixture.Engine.PlanLegacyMicrosoftUpgrade(raw, "synthetic-device").Count);
    }
    private static string Encrypt(string value, string identify = "synthetic-device") => LegacySettingsCrypto.Encrypt(value, "PCL" + identify);
    private static string Decrypt(string value) => LegacySettingsCrypto.Decrypt(value, "PCLsynthetic-device");
    private static void PreferenceRollback() {
        var fixture = new Fixture();
        var old = new Store();
        var pcl = new Store();
#pragma warning disable CA1416 // Inert RegistryValueKind metadata only.
        old.Values["LaunchArgumentJavaAll"] = ("[]", RegistryValueKind.String);
        old.Values["LaunchFolders"] = ("broken-old-snapshot", RegistryValueKind.String);
        pcl.Values["LaunchFolders"] = ("", RegistryValueKind.String);
#pragma warning restore CA1416
        old.FailAfterSetOnce = "LivingPclSharedPreferencesMigrated";
        Throws<InvalidOperationException>(() => fixture.Engine.MigrateSharedPreferences(old, pcl));
#pragma warning disable CA1416 // Inert RegistryValueKind metadata only.
        Equal(false, pcl.Values.ContainsKey("LaunchArgumentJavaAll"));
#pragma warning restore CA1416
        Equal("", pcl.GetValue("LaunchFolders"));
        Equal("[]", old.GetValue("LaunchArgumentJavaAll"));
        // LF deliberately does not roll back an already persisted migration marker.
#pragma warning disable CA1416 // Inert RegistryValueKind metadata only.
        old.Values.Remove("LivingPclSharedPreferencesMigrated");
#pragma warning restore CA1416
        fixture.Engine.MigrateSharedPreferences(old, pcl);
        Equal("[]", pcl.GetValue("LaunchArgumentJavaAll"));
        Equal("True", old.GetValue("LivingPclSharedPreferencesMigrated"));
        Equal<string?>(null, LegacySettingsEngine<Instance, Entry, Plan>.NormalizeSharedPreference(fixture.Entries["ToolDownloadThread"], "256"));
        Equal("255", LegacySettingsEngine<Instance, Entry, Plan>.NormalizeSharedPreference(fixture.Entries["ToolDownloadThread"], "255"));
    }
    private enum LoginKind { Legacy }
    private sealed class Instance {
        public readonly string Path;
        public Instance(string path) => Path = path;
    }
    private sealed class Plan : LegacyAccountMigrationPlan { }
    private sealed class Entry : LegacySettingData<Instance> {
        public LegacySettingSource Source;
        public Action<Entry, Instance?> Saver = null!;
        public Entry(string key, object? value, LegacySettingSource source, bool encrypted, Action<object>? changed)
            : base(key, value, encrypted, changed, (_, message) => throw new Exception(message)) => Source = source;
        public override LegacySettingSource GetSourceCode() => Source;
        protected override string GetInstancePath(Instance instance) => instance.Path;
        public override void Save(Instance? instance = null) => Saver(this, instance);
    }
    private sealed class Fixture {
        public readonly Dictionary<string, Entry> Entries;
        public readonly Dictionary<(string File, string Key), string?> Ini = new();
        public readonly List<string> Events = new();
        public readonly Store Pcl = new();
        public int OpenCount;
        public readonly LegacySettingsEngine<Instance, Entry, Plan> Engine;
        public Fixture(Action<Exception?, string, LegacySettingsLogLevel, bool>? log = null, Func<string, List<string>>? accountKeys = null) {
            Entries = LegacySettingsDefinitions.Create((key, value, source, encrypted, changed) => new Entry(key, value, source, encrypted, changed),
                key => key switch {
                    "LoginType" => LoginKind.Legacy, "UiLauncherHue" => 225, "UiLauncherSat" => 100,
                    "UiLauncherDelta" => 115, "UiLauncherLight" => 40, "UiBackgroundOpacity" => 748,
                    _ => throw new Exception("Unexpected host default: " + key)
                }, new Dictionary<string, Action<object>>());
            Engine = new LegacySettingsEngine<Instance, Entry, Plan>(() => Entries, () => this, () => new Plan(), new LegacySettingsHost<Instance> {
                InstancePath = instance => instance.Path, Identify = () => "synthetic-device", RegistryFolder = () => "LivingPCL",
                ReadIni = (file, key, fallback) => Ini.TryGetValue((file, key), out string? value) ? value : fallback,
                WriteIni = (file, key, value) => { Ini[(file, key)] = value; Events.Add("save:" + key); },
                DeleteIni = (file, key) => Ini.Remove((file, key)), HasIni = (file, key) => Ini.ContainsKey((file, key)),
                ReadRegistry = (_, key, fallback) => Pcl.GetValue(key, fallback) as string,
#pragma warning disable CA1416 // Inert RegistryValueKind metadata only.
                WriteRegistry = (_, key, value) => Pcl.SetValue(key, value!, RegistryValueKind.String),
                HasRegistry = (_, key) => Pcl.Values.ContainsKey(key), OpenRegistry = (_, _, _) => { OpenCount++; return Pcl; },
#pragma warning restore CA1416
                IdentifyCandidates = accountKeys ?? (_ => new List<string>()), Log = log ?? ((_, _, _, _) => { })
            });
            foreach (Entry entry in Entries.Values) entry.Saver = (value, instance) => Engine.SaveEntry(value, instance);
        }
    }
    private sealed class Store : ILegacySettingsStore {
#pragma warning disable CA1416 // Inert RegistryValueKind metadata only.
        public readonly Dictionary<string, (object Value, RegistryValueKind Kind)> Values = new(StringComparer.Ordinal);
#pragma warning restore CA1416
        public readonly List<string> Writes = new();
        public string? FailAfterSetOnce, FailAfterDeleteOnce;
        public string[]? WritesBeforeFailure;
#pragma warning disable CA1416 // Inert RegistryValueKind metadata only.
        public object? GetValue(string name, object? defaultValue = null, bool doNotExpandEnvironmentNames = false) => Values.TryGetValue(name, out var item) ? item.Value : defaultValue;
        public RegistryValueKind GetValueKind(string name) => Values[name].Kind;
#pragma warning restore CA1416
        public void SetValue(string name, object value, RegistryValueKind kind) {
#pragma warning disable CA1416 // Inert RegistryValueKind metadata only.
            Values[name] = (value, kind); Writes.Add(name);
#pragma warning restore CA1416
            if (name == FailAfterSetOnce) { FailAfterSetOnce = null; WritesBeforeFailure = Writes.ToArray(); throw new InvalidOperationException("synthetic set failure"); }
        }
        public void DeleteValue(string name, bool throwOnMissingValue) {
#pragma warning disable CA1416 // Inert RegistryValueKind metadata only.
            Values.Remove(name);
#pragma warning restore CA1416
            if (name == FailAfterDeleteOnce) { FailAfterDeleteOnce = null; throw new InvalidOperationException("synthetic deletion failure"); }
        }
        public void Dispose() { }
    }
    private static void Equal<T>(T expected, T actual) {
        if (!Equals(expected, actual)) throw new Exception($"Expected {expected}, got {actual}.");
    }
    private static void Sequence<T>(IEnumerable<T> expected, IEnumerable<T> actual) {
        if (!expected.SequenceEqual(actual)) throw new Exception("Sequence mismatch.");
    }
    private static void Throws<T>(Action action) where T : Exception {
        try { action(); } catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }
}
