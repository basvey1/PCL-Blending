// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace PCL;

/// <summary>The three ways to sign in that the account system offers.</summary>
internal enum AccountMethod { Microsoft, Offline, External }

/// <summary>The account the launcher will use: shown name, avatar, a one-line description of the method, and its identity.</summary>
internal sealed record AccountIdentity(string Name, ImageSource? Avatar, string Method, bool SignedIn, string Key,
    bool Microsoft, SkinSiteCharacter? Site, string RawName);

/// <summary>
/// Account operations shared by the classic account panel, the classic account page and the workbench workspace.
/// Every action still runs through the original login pages (<see cref="PageLaunchLeft"/>, <see cref="PageLoginMs"/>,
/// <see cref="PageLoginMsSkin"/>, <see cref="PageLoginLegacy"/>), which own sessions, saved accounts and skins.
/// </summary>
internal static class ClassicAccountOps
{
    /// <summary>Reads the current account from the original login pages.</summary>
    internal static AccountIdentity ReadIdentity(PageLaunchLeft source)
    {
        SkinSiteCharacter? siteCharacter = GlassSkinSites.Current(GlassSkinSites.Load());
        bool siteMode = siteCharacter is not null;
        bool microsoft = !siteMode && source.RadioLoginType5.Checked;
        bool microsoftSignedIn = MicrosoftSignedIn(source);
        string kind = siteMode ? "Auth" : microsoft ? "Ms" : "Legacy";
        var skinRequest = siteCharacter is null ? LaunchPageRuntime.Skins.Input(kind) : LaunchPageRuntime.SkinSiteRequest(siteCharacter);
        string name = kind == "Legacy" ? LaunchPageRuntime.Skins.OfflineAccountName() :
            siteMode || microsoft && microsoftSignedIn ? skinRequest.Name : "";
        ImageSource? avatar = string.IsNullOrWhiteSpace(name) ? null : LaunchPageRuntime.Avatar(kind, skinRequest);
        string siteName = siteCharacter?.Site.Name ?? "";
        string method = siteMode
            ? (siteName.Length > 0 ? siteName + " · 外置登录" : "外置登录账号")
            : microsoft ? (microsoftSignedIn ? "正版账号 · Microsoft" : "正版账号 · 未登录") : "离线账号";
        string shownName = string.IsNullOrWhiteSpace(name) ? "未登录" : name;
        string key = siteCharacter?.Key ?? string.Join("|", kind, shownName, method, skinRequest.Server, skinRequest.Id);
        return new AccountIdentity(shownName, avatar, method, !string.IsNullOrWhiteSpace(name), key, microsoft, siteCharacter, name);
    }

    internal static bool SiteMode => GlassSkinSites.CurrentForLaunch() is not null;

    internal static bool MicrosoftSignedIn(PageLaunchLeft source) =>
        ModMain.FrmLoginMsSkin is { } skin && source.PanLogin.Children.Contains(skin);

    internal static AccountMethod CurrentMethod(PageLaunchLeft source) =>
        SiteMode ? AccountMethod.External : source.RadioLoginType5.Checked ? AccountMethod.Microsoft : AccountMethod.Offline;

    /// <summary>Microsoft or offline: leaves a skin-site character first, then switches the original method tab.</summary>
    internal static void UseMethod(PageLaunchLeft source, AccountMethod method)
    {
        if (method == AccountMethod.External) return;
        MyRadioButton target = method == AccountMethod.Microsoft ? source.RadioLoginType5 : source.RadioLoginType0;
        if (GlassSkinSites.IsActive)
        {
            GlassSkinSites.Deactivate();
            // Switch the original page at once (no animated swap) so no view ever reads the old page.
            if (!target.Checked) target.Checked = true;
            source.RefreshPage(true, false);
        }
        else if (!target.Checked) target.PerformClick();
    }

    // ---------- Microsoft ----------

    internal static IReadOnlyList<string> SavedMicrosoftAccounts()
    {
        try
        {
            string json = Settings.Get<string>("LoginMsJson");
            if (string.IsNullOrWhiteSpace(json)) return Array.Empty<string>();
            return Newtonsoft.Json.Linq.JObject.Parse(json).Properties().Select(property => property.Name).Where(name => name.Length > 0).ToList();
        }
        catch (Exception) { return Array.Empty<string>(); }
    }

    /// <summary>
    /// Switching to another saved Microsoft account signs out of the current one (it stays saved and the original page
    /// reloads its list), then selects that account in the original list and logs in.
    /// </summary>
    internal static void UseMicrosoft(PageLaunchLeft source, string name, Action? after = null) => ViaLoginPage(source, page =>
    {
        int index = page.ComboAccounts.Items.Cast<object>().ToList().FindIndex(item => item is MyListItem row && row.Title == name);
        if (index < 0) return;
        page.ComboAccounts.SelectedIndex = index;
        page.BtnLogin.PerformClick();
    }, after);

    /// <summary>Starts the original Microsoft sign-in for a new account.</summary>
    internal static void AddMicrosoft(PageLaunchLeft source, Action? after = null) => ViaLoginPage(source, page =>
    {
        int index = page.ComboAccounts.Items.Cast<object>().ToList().FindIndex(item => item is MyComboBoxItem);
        if (index >= 0) page.ComboAccounts.SelectedIndex = index;
        page.BtnLogin.PerformClick();
    }, after);

    private static void ViaLoginPage(PageLaunchLeft source, Action<PageLoginMs> act, Action? after)
    {
        bool switching = CurrentMethod(source) != AccountMethod.Microsoft;
        UseMethod(source, AccountMethod.Microsoft);
        if (MicrosoftSignedIn(source) && ModMain.FrmLoginMsSkin is { } skin) skin.BtnExit.PerformClick();
        else if (!switching && ModMain.FrmLoginMs is PageLoginMs loginPage) { act(loginPage); after?.Invoke(); return; }
        // Signing out or changing the method swaps the original login page; act once it is in place.
        source.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (ModMain.FrmLoginMs is PageLoginMs page) act(page);
            after?.Invoke();
        }));
    }

    internal static void SignOutMicrosoft(PageLaunchLeft source)
    {
        if (MicrosoftSignedIn(source)) ModMain.FrmLoginMsSkin?.BtnExit.PerformClick();
    }

    /// <summary>Microsoft sign-in progress (one overall value), or null when no sign-in is running.</summary>
    internal static double? MicrosoftLoginProgress()
    {
        var loader = ModLaunch.McLoginMsLoader;
        return loader is not null && loader.State == ModBase.LoadState.Loading ? Math.Clamp(loader.Progress, 0, 1) : null;
    }

    // ---------- Offline ----------

    /// <summary>
    /// The saved offline names (LoginLegacyName, most recent first), whichever method is in use; while offline, the
    /// name typed on the original page comes first.
    /// </summary>
    internal static string[] OfflinePlayers()
    {
        IEnumerable<string> names = (Settings.Get<string>("LoginLegacyName") ?? "")
            .Split('¨', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (Settings.Get<ModLaunch.McLoginType>("LoginType") == ModLaunch.McLoginType.Legacy)
            names = names.Prepend(LaunchPageRuntime.Skins.OfflineAccountName());
        return names.Where(name => name.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// <summary>
    /// The offline account in use is the first entry of the original saved name list (LoginLegacyName); switching
    /// moves the name to the front of that list, selects the offline method and updates the page.
    /// </summary>
    internal static void UseOffline(PageLaunchLeft source, string name)
    {
        name = name.Replace("¨", string.Empty).Trim();
        if (name.Length == 0) return;
        try
        {
            var names = Settings.UpdateLegacyNames(items =>
            {
                items.RemoveAll(item => item.Equals(name, StringComparison.OrdinalIgnoreCase));
                items.Insert(0, name);
            });
            if (ModMain.FrmLoginLegacy is PageLoginLegacy page)
            {
                page.ComboName.ItemsSource = names;
                page.ComboName.Text = name;
            }
            UseMethod(source, AccountMethod.Offline);
            source.RefreshPage(false, false);
            PageLaunchLeft.SkinLegacy.Start();
        }
        catch (Exception error) { Logger.Error(error, "切换离线账号失败", LogBehavior.Toast); }
    }

    /// <summary>Why an offline name cannot be used, or null when it can.</summary>
    internal static string? OfflineNameError(string name)
    {
        name = name.Trim();
        if (name.Length == 0) return "请输入游戏用户名。";
        return name.Length > 16 ? "游戏用户名不能超过 16 个字符。" : null;
    }

    /// <summary>The original warning for names Minecraft 1.18+ may reject, or null.</summary>
    internal static string? OfflineNameWarning(string name) =>
        name.Trim().All(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_') ? null
            : "玩家名如果包含英文、数字、下划线以外的内容，可能会无法进入 Minecraft 1.18 以后的世界！";

    // ---------- Removing saved accounts ----------

    /// <summary>Removes a saved account the same way the original account lists do. Returns false when it failed.</summary>
    internal static bool DeleteAccount(string name, bool microsoft)
    {
        try
        {
            if (microsoft)
            {
                Settings.UpdateMicrosoftAccounts(accounts => accounts.Property(name, StringComparison.OrdinalIgnoreCase)?.Remove());
                if (ModMain.FrmLoginMs is PageLoginMs page &&
                    page.ComboAccounts.Items.OfType<MyListItem>().FirstOrDefault(item => string.Equals(item.Title, name, StringComparison.OrdinalIgnoreCase)) is MyListItem row)
                {
                    if (ReferenceEquals(page.ComboAccounts.SelectedItem, row)) page.ComboAccounts.SelectedIndex = 0;
                    page.ComboAccounts.Items.Remove(row);
                }
            }
            else
            {
                var names = Settings.UpdateLegacyNames(items => items.RemoveAll(item => item.Equals(name, StringComparison.OrdinalIgnoreCase)));
                if (ModMain.FrmLoginLegacy is PageLoginLegacy offline)
                {
                    offline.ComboName.ItemsSource = names;
                    if (string.Equals(offline.ComboName.Text, name, StringComparison.OrdinalIgnoreCase)) offline.ComboName.Text = names.Any() ? names[0] : string.Empty;
                }
            }
            return true;
        }
        catch (Exception error)
        {
            Logger.Error(error, "删除账号失败", LogBehavior.Toast);
            return false;
        }
    }

    // ---------- Skin sites (Yggdrasil 外置登录) ----------

    internal static void DeleteSite(PageLaunchLeft source, SkinSite site)
    {
        List<SkinSite> sites = GlassSkinSites.Load();
        bool inUse = GlassSkinSites.Current(sites) is { } current && GlassSkinSites.SameServer(current.Site.Server, site.Server);
        sites.RemoveAll(item => GlassSkinSites.SameServer(item.Server, site.Server));
        GlassSkinSites.Save(sites);
        if (!inUse) return;
        GlassSkinSites.Deactivate();
        source.RefreshPage(true, false);
    }

    /// <summary>Saves a signed-in site account (merging into a saved server) and returns that saved server.</summary>
    internal static SkinSite SaveSiteAccount(string server, string typedName, string metaName, string register, SkinSiteAccount account)
    {
        List<SkinSite> sites = GlassSkinSites.Load();
        SkinSite? saved = sites.FirstOrDefault(item => GlassSkinSites.SameServer(item.Server, server));
        if (saved is null) { saved = new SkinSite { Server = server }; sites.Add(saved); }
        saved.Name = typedName.Length > 0 ? typedName : saved.Name.Length > 0 ? saved.Name : metaName.Length > 0 ? metaName : new Uri(server).Host;
        if (register.Length > 0) saved.Register = register;
        saved.Accounts.RemoveAll(item => string.Equals(item.Username, account.Username, StringComparison.OrdinalIgnoreCase));
        saved.Accounts.Add(account);
        GlassSkinSites.Save(sites);
        return saved;
    }

    /// <summary>
    /// Binds the account's token to the character, saves it and makes it the account in use through the original
    /// Authlib-Injector login page (which then loads its skin like any other account).
    /// </summary>
    internal static async Task<bool> UseCharacterAsync(PageLaunchLeft source, SkinSiteCharacter character)
    {
        try
        {
            await GlassSkinSites.UseCharacter(character);
            source.RefreshPage(false, false);
            ModMain.FrmLoginAuthSkin?.Reload(false);
            PageLaunchLeft.SkinAuth.Start(IsForceRestart: true);
            return true;
        }
        catch (SkinSiteException failure) { ModMain.Hint("切换外置登录角色失败：" + failure.Message, ModMain.HintType.Red); }
        catch (Exception failure) { Logger.Error(failure, "切换外置登录角色失败", LogBehavior.Toast); }
        return false;
    }

    internal static string SiteHost(SkinSite site) =>
        Uri.TryCreate(site.Server, UriKind.Absolute, out Uri? uri) ? uri.Host : site.Server;

    // ---------- Original account menus ----------

    // Changing the skin or cape lives in the skin library; the account menu keeps the rest (save, refresh, …).
    private static readonly HashSet<string> LibraryHandled = new(StringComparer.Ordinal) { "修改皮肤", "修改披风", "刷新披风列表", "更换披风", "更换皮肤", "保存皮肤文件", "另存为" };

    /// <summary>The original skin menu of the account in use, without the entries the skin library replaces.</summary>
    internal static ContextMenu? SkinMenu(PageLaunchLeft source)
    {
        ContextMenu? menu = SiteMode ? ModMain.FrmLoginAuthSkin?.Skin.ContextMenu
            : source.RadioLoginType5.Checked && MicrosoftSignedIn(source) ? ModMain.FrmLoginMsSkin?.BtnSkin.ContextMenu : null;
        if (menu is null) return null;
        foreach (MenuItem item in menu.Items.OfType<MenuItem>())
            if (item.Header is string header && LibraryHandled.Contains(header)) item.Visibility = Visibility.Collapsed;
        var entries = menu.Items.OfType<Control>().ToList();
        for (int index = 0; index < entries.Count; index++)
            if (entries[index] is Separator separator)
            {
                bool before = entries.Take(index).Any(entry => entry is MenuItem { Visibility: Visibility.Visible });
                bool after = entries.Skip(index + 1).TakeWhile(entry => entry is not Separator).Any(entry => entry.Visibility == Visibility.Visible);
                separator.Visibility = before && after ? Visibility.Visible : Visibility.Collapsed;
            }
        return menu.Items.OfType<MenuItem>().Any(item => item.Visibility == Visibility.Visible) ? menu : null;
    }

    /// <summary>The original "修改信息" menu of a signed-in Microsoft account.</summary>
    internal static ContextMenu? EditMenu(PageLaunchLeft source) =>
        source.RadioLoginType5.Checked && MicrosoftSignedIn(source) ? ModMain.FrmLoginMsSkin?.BtnEdit.ContextMenu : null;

    /// <summary>Opens a classic context menu below <paramref name="anchor"/>.</summary>
    internal static void ShowMenu(ContextMenu menu, UIElement anchor)
    {
        menu.PlacementTarget = anchor;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }
}
