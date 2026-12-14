// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using MeloongCore;

namespace PCL;

internal sealed partial class OnboardingBackend
{
    private static readonly SemaphoreSlim OnboardingSignInGate = new(1);
    private static readonly OnboardingResult AccountBusy = new(false, "登录或启动任务尚未结束，请稍后再试。");

    public Task<OnboardingResult> SignInMicrosoftAsync(Action<OnboardingDeviceCode> showCode, CancellationToken cancellation) =>
        RunOnboardingSignInAsync(async dispatcher =>
        {
            if (OnboardingAccountBusy()) return AccountBusy;
            var session = await Task.Run(() => AuthenticateOnboardingMicrosoft(showCode, cancellation), cancellation)
                .WaitAsync(cancellation).ConfigureAwait(false);
            return await RunOnboardingAccountCommand(dispatcher, () =>
            {
                if (OnboardingAccountBusy()) return AccountBusy;
                Settings.SaveMicrosoftSession(session, "", () => cancellation.IsCancellationRequested);
                if (!LauncherAccountSession.SelectPrimary(ModLaunch.McLoginType.Ms)) return AccountBusy;
                Settings.Set("HintBuy", true);
                return new OnboardingResult(true, "已登录 Microsoft 账号。");
            }, cancellation).ConfigureAwait(false);
        }, "新手引导 Microsoft 登录失败", cancellation);

    public Task<OnboardingResult> SignInOfflineAsync(string playerName, CancellationToken cancellation) =>
        RunOnboardingSignInAsync(dispatcher => RunOnboardingAccountCommand(dispatcher, () =>
        {
            string name = playerName.Trim();
            if (name.Length > 16) return new OnboardingResult(false, "玩家名最多可用 16 个字符。");
            name = name.Replace("¨", "", StringComparison.Ordinal).Trim();
            string validation = LauncherApplicationServices.Accounts.Validate(new ModLaunch.McLoginLegacy { UserName = name });
            if (validation.Length > 0) return new OnboardingResult(false, validation);

            cancellation.ThrowIfCancellationRequested();
            if (OnboardingAccountBusy() || !LauncherAccountSession.SelectPrimary(ModLaunch.McLoginType.Legacy)) return AccountBusy;
            LauncherAccountSession.SelectOffline(name);
            if (LauncherAccountSession.Current != ModLaunch.McLoginType.Legacy || LauncherAccountSession.OfflineName != name)
                throw new OnboardingSignInFailure("无法选用离线账号，请重试。");
            return new OnboardingResult(true, name.Any(character => !char.IsAscii(character))
                ? $"已使用离线账号「{name}」，非 ASCII 字符可能引起兼容问题。"
                : $"已使用离线账号「{name}」。");
        }, cancellation), "新手引导离线登录失败", cancellation);

    public Task<OnboardingResult> SignInExternalAsync(string server, string username, string password, CancellationToken cancellation) =>
        RunOnboardingSignInAsync(async dispatcher =>
        {
            if (string.IsNullOrWhiteSpace(server)) return new OnboardingResult(false, "请填写 Yggdrasil 地址。");
            string user = username.Trim();
            if (user.Length == 0 || string.IsNullOrEmpty(password)) return new OnboardingResult(false, "请填写账号和密码。");
            if (OnboardingAccountBusy()) return AccountBusy;

            using var transport = CreateOnboardingSignInClient();
            // GlassSkinSites accepts a transport. Disposing this attempt's client also stops follow-up requests.
            using var registration = cancellation.Register(transport.Dispose);
            try
            {
                Uri? redirect = null;
                var result = await GlassSkinSites.SignIn(server, user, password, rememberPassword: false,
                    approveCrossOrigin: (_, target) => { redirect = target; return false; }, transport: transport)
                    .WaitAsync(cancellation).ConfigureAwait(false);
                if (result is not { } signedIn)
                    return new OnboardingResult(false, $"请确认并直接填写最终的 HTTPS 验证地址 {redirect}。");

                return await RunOnboardingAccountCommand(dispatcher, () => SelectOnboardingExternalAsync(
                    signedIn.Server, signedIn.Name, signedIn.Register, signedIn.Account, dispatcher, transport, cancellation), cancellation)
                    .Unwrap().ConfigureAwait(false);
            }
            catch (SkinSiteException error)
            {
                cancellation.ThrowIfCancellationRequested();
                // Servers may return arbitrary error text. Keep player messages and logs local to the launcher.
                string message = error.Message switch
                {
                    "外置登录需要有效的 HTTPS 验证地址。" or "这个地址不是 Yggdrasil 验证服务器。" or
                    "账号或密码错误。" or "这个账号还没有角色，请先在网站上创建角色。" or
                    "验证服务器重定向了登录请求，请填写最终的 HTTPS API 地址。" => error.Message,
                    _ when error.InnerException is HttpRequestException or OperationCanceledException => "无法连接到验证服务器，请稍后重试。",
                    _ => "外置登录失败，请检查验证地址和账号信息。"
                };
                throw new OnboardingSignInFailure(message, error.InnerException);
            }
        }, "新手引导外置登录失败", cancellation);

    private async Task<OnboardingResult> SelectOnboardingExternalAsync(string server, string name, string register,
        SkinSiteAccount account, Dispatcher dispatcher, HttpClient transport, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (OnboardingAccountBusy()) return AccountBusy;

        var profile = account.Profiles[0];
        if (string.IsNullOrWhiteSpace(profile.Name)) return new(false, "验证服务器没有返回角色名称。");
        bool multipleProfiles = account.Profiles.Count > 1;
        string previous = Settings.Get<string>("LfSkinSites");
        var sites = GlassSkinSites.Load();
        var site = sites.FirstOrDefault(item => GlassSkinSites.SameServer(item.Server, server));
        if (site is null)
        {
            site = new SkinSite { Server = server };
            sites.Add(site);
        }
        if (site.Name.Length == 0) site.Name = name.Length > 0 ? name : new Uri(server).Host;
        if (register.Length > 0) site.Register = register;
        site.Accounts.RemoveAll(item => string.Equals(item.Username, account.Username, StringComparison.OrdinalIgnoreCase));
        site.Accounts.Add(account);

        // Character selection reads the saved account. Roll back this staging write if the switch fails.
        cancellation.ThrowIfCancellationRequested();
        GlassSkinSites.Save(sites);
        string staged = Settings.Get<string>("LfSkinSites");
        bool selected = false;
        try
        {
            var character = new SkinSiteCharacter(site, account, profile);
            selected = await LauncherAccountSession.SelectExternalCharacterAsync(this, character, dispatcher,
                () => cancellation.IsCancellationRequested, transport);
            if (!selected)
            {
                cancellation.ThrowIfCancellationRequested();
                return AccountBusy;
            }
            LauncherAccountSession.LoadActiveSkin(force: true);
            return new(true, multipleProfiles ? $"已选用第一个角色「{profile.Name}」。" : $"已登录角色「{profile.Name}」。");
        }
        finally
        {
            if (!selected && Settings.Get<string>("LfSkinSites") == staged)
            {
                try { Settings.WriteSkinSiteAccounts(previous); }
                catch (Exception error) { Logger.Warn(error, "恢复外置登录账号记录失败", LogBehavior.None); }
            }
        }
    }

    private static bool OnboardingAccountBusy() =>
        LauncherApplicationServices.IsLaunchActive() || LauncherApplicationServices.IsAccountOperationActive();

    private static Task<T> RunOnboardingAccountCommand<T>(Dispatcher dispatcher, Func<T> command, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        return dispatcher.CheckAccess() ? Task.FromResult(command()) : dispatcher.InvokeAsync(command, DispatcherPriority.Normal, cancellation).Task;
    }

    private static async Task<OnboardingResult> RunOnboardingSignInAsync(Func<Dispatcher, Task<OnboardingResult>> signIn,
        string logMessage, CancellationToken cancellation)
    {
        try
        {
            await OnboardingSignInGate.WaitAsync(cancellation).ConfigureAwait(false);
            try
            {
                cancellation.ThrowIfCancellationRequested();
                return await signIn(System.Windows.Application.Current.Dispatcher).ConfigureAwait(false);
            }
            finally { OnboardingSignInGate.Release(); }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { return new(false, "已取消登录。"); }
        catch (Exception error)
        {
            Logger.Warn(error, logMessage, LogBehavior.None);
            string message = error switch
            {
                OnboardingSignInFailure => error.Message,
                _ when error.Message.StartsWith('$') => error.Message[1..].Split('\r', '\n')[0],
                _ => "登录失败，请稍后重试。"
            };
            return new(false, message);
        }
    }

    private static HttpClient CreateOnboardingSignInClient()
    {
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            Timeout = TimeSpan.FromSeconds(20)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("PCL-Living-Fork");
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("zh-CN");
        return client;
    }

    internal sealed class OnboardingSignInFailure(string message, Exception? inner = null) : Exception(message, inner);
}
