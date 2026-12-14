#nullable disable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using MeloongCore;
using MeloongCore.Extensions;
using Microsoft.VisualBasic;
using Microsoft.VisualBasic.CompilerServices;
using Newtonsoft.Json.Linq;

namespace PCLCS;
public sealed partial class LegacyLaunchEngine<TInstance, TState, TCard, TOptions, TData, TServer, TMicrosoft, TOffline, TWatcher>
    where TInstance : LegacyMcInstance<TInstance, TState, TCard>
    where TState : struct, Enum where TCard : struct, Enum where TOptions : class, ILegacyLaunchOptions<TInstance>, new()
    where TData : class, ILegacyLaunchLoginData where TServer : TData, ILegacyLaunchServerData
    where TMicrosoft : TData, ILegacyLaunchMicrosoftData where TOffline : TData, ILegacyLaunchOfflineData where TWatcher : class {
public string McLoginName()
    {
        // 根据当前登录方式优先返回
        switch (Setting<LegacyLaunchLoginType>("LoginType"))
        {
            case LegacyLaunchLoginType.Ms:
                {
                    if (!string.IsNullOrEmpty(Setting<string>("CacheMsV2Name")))
                        return Setting<string>("CacheMsV2Name");
                    break;
                }
            case LegacyLaunchLoginType.Legacy:
                {
                    if (!string.IsNullOrEmpty(Setting<string>("LoginLegacyName")))
                        return Setting<string>("LoginLegacyName").ToString().BeforeFirst("¨");
                    break;
                }
        }
        // 查找所有可能的项
        if (!string.IsNullOrEmpty(Setting<string>("CacheMsV2Name")))
            return Setting<string>("CacheMsV2Name");
        if (!string.IsNullOrEmpty(Setting<string>("LoginLegacyName")))
            return Setting<string>("LoginLegacyName").ToString().BeforeFirst("¨");
        return null;
    }


public string McLoginAble()
    {
        switch (Setting<LegacyLaunchLoginType>("LoginType"))
        {
            case LegacyLaunchLoginType.Ms:
                {
                    if (string.IsNullOrEmpty(Setting<string>("CacheMsV2OAuthRefresh")))
                    {
                        return host.CurrentLoginValidation(5);
                    }
                    else
                    {
                        return "";
                    }
                }
            case LegacyLaunchLoginType.Legacy:
                {
                    return host.CurrentLoginValidation(0);
                }
            case LegacyLaunchLoginType.Auth:
                return host.CurrentLoginValidation(3);
            case LegacyLaunchLoginType.Nide:
                return "请在账号页重新选择登录方式。";

            default:
                {
                    return "未知的登录方式";
                }
        }
    }


public string McLoginAble(TData LoginData)
    {
        switch (((LegacyLaunchLoginType)LoginData.TypeCode))
        {
            case LegacyLaunchLoginType.Ms:
                {
                    return host.LoginValidation(5, LoginData);
                }
            case LegacyLaunchLoginType.Legacy:
                {
                    return host.LoginValidation(0, LoginData);
                }
            case LegacyLaunchLoginType.Nide:
                return "请在账号页重新选择登录方式。";
            case LegacyLaunchLoginType.Auth:
                {
                    return host.LoginValidation(3, LoginData);
                }

            default:
                {
                    return "未知的登录方式";
                }
        }
    }


public TData McLoginInput()
    {
        TData LoginData = null;
        var LoginType = Setting<LegacyLaunchLoginType>("LoginType");
        try
        {
            switch (LoginType)
            {
                case LegacyLaunchLoginType.Legacy:
                    {
                        LoginData = host.LoginInput(0, false);
                        break;
                    }
                case LegacyLaunchLoginType.Ms:
                    {
                        if (string.IsNullOrEmpty(Setting<string>("CacheMsV2OAuthRefresh")))
                        {
                            LoginData = host.LoginInput(5, false);
                        }
                        else
                        {
                            LoginData = host.LoginInput(5, true);
                        }

                        break;
                    }
                case LegacyLaunchLoginType.Auth:
                    LoginData = host.LoginInput(3, false);
                    break;
            }
            return LoginData;
        }
        catch (Exception ex)
        {
            throw new Exception($"获取登录输入信息失败（{LoginType}）", ex);
        }
    }


public void McLoginMsStart(LegacyLaunchTask<TMicrosoft, ILegacyLaunchLoginResult> Data)
    {
        var Input = Data.Input;
        string LogUsername = Input.UserName;
        McLaunchLog("登录方式：正版（" + (string.IsNullOrEmpty(LogUsername) ? "尚未登录" : LogUsername) + "）");
        Data.Progress = 0.05d;
        // 检查是否已经登录完成
        var Cached = host.AccountSnapshot("CacheMsV2");
        long ExpiresAt = Conversions.ToLong(Cached["CacheMsV2Expires"]);
        if (!Data.IsForceRestarting && ExpiresAt > 0L && ExpiresAt > ToUnixTimestampUtc(DateTime.UtcNow) && (Input.UserName ?? "") == (Conversions.ToString(Cached["CacheMsV2Name"]) ?? "")) // 不要求强行重启
                                                                                                                                                                                       // AccessToken 尚未过期
        {
            Data.Output = new LegacyLaunchLoginResult()
            {
                Name = Input.UserName,
                Type = "Microsoft",
                AccessToken = Conversions.ToString(Cached["CacheMsV2Access"]),
                Uuid = Conversions.ToString(Cached["CacheMsV2Uuid"]),
                ClientToken = Conversions.ToString(Cached["CacheMsV2Uuid"]),
                ProfileJson = Conversions.ToString(Cached["CacheMsV2ProfileJson"])
            };
            McLaunchLog("无需登录，AccessToken 尚未过期");
            goto SkipLogin;
        }
        // 尝试登录
        (string OAuthAccessToken, string OAuthRefreshToken) OAuthTokens;
        if (string.IsNullOrEmpty(Input.OAuthRefreshToken)) OAuthTokens = MsLoginStep1New(Data);
        else {
            OAuthTokens = MsLoginStep1Refresh(Input.OAuthRefreshToken);
            if (OAuthTokens.OAuthAccessToken == "Relogin") OAuthTokens = MsLoginStep1New(Data);
        }
        if (Data.IsCanceled)
            throw new OperationCanceledException();
        Data.Progress = 0.25d;
        if (Data.IsCanceled)
            throw new OperationCanceledException();
        string OAuthAccessToken = OAuthTokens.OAuthAccessToken;
        string OAuthRefreshToken = OAuthTokens.OAuthRefreshToken;
        string XBLToken = MsLoginStep2(OAuthAccessToken);
        Data.Progress = 0.4d;
        if (Data.IsCanceled)
            throw new OperationCanceledException();
        var Tokens = MsLoginStep3(XBLToken);
        Data.Progress = 0.55d;
        if (Data.IsCanceled)
            throw new OperationCanceledException();
        var LoginResult = MsLoginStep4(Tokens);
        ExpiresAt = LoginResult.ExpiresAt;
        Data.Progress = 0.7d;
        if (Data.IsCanceled)
            throw new OperationCanceledException();
        MsLoginStep5(LoginResult.AccessToken);
        Data.Progress = 0.85d;
        if (Data.IsCanceled)
            throw new OperationCanceledException();
        var Result = MsLoginStep6(LoginResult.AccessToken);
        Data.Progress = 0.98d;
        // 输出登录结果
        host.SaveMicrosoftSession(new Dictionary<string, object>() { { "CacheMsV2OAuthRefresh", OAuthRefreshToken }, { "CacheMsV2Access", LoginResult.AccessToken }, { "CacheMsV2Uuid", Result.UUID }, { "CacheMsV2Name", Result.UserName }, { "CacheMsV2ProfileJson", Result.ProfileJson }, { "CacheMsV2Expires", LoginResult.ExpiresAt } }, Input.UserName, () => Data.IsCanceled);
        Data.Output = new LegacyLaunchLoginResult() { AccessToken = LoginResult.AccessToken, Name = Result.UserName, Uuid = Result.UUID, Type = "Microsoft", ClientToken = Result.UUID, ProfileJson = Result.ProfileJson };
    // 结束
    SkipLogin:
        ;

        McLaunchLog($"微软登录结束，AccessToken 将在 {DateTimeOffset.FromUnixTimeSeconds(ExpiresAt).LocalDateTime} 过期");
        host.WriteSetting("HintBuy", true); // 关闭正版购买提示
    }


public void McLoginLegacyStart(LegacyLaunchTask<TOffline, ILegacyLaunchLoginResult> Data)
    {
        var Input = Data.Input;
        McLaunchLog("登录方式：离线（" + Input.UserName + "）");
        Data.Progress = 0.1d;
        {
            var withBlock = Data.Output;
            withBlock.Name = Input.UserName;
            withBlock.Uuid = Conversions.ToString(McLoginLegacyUuid(Input.UserName));
            withBlock.Type = "Legacy";
        }
        // 将结果扩展到所有项目中
        Data.Output.AccessToken = Data.Output.Uuid;
        Data.Output.ClientToken = Data.Output.Uuid;
        // 保存启动记录
        host.UpdateLegacyNames(Names =>
        {
            Names.RemoveAll(Name => Name.Equals(Input.UserName, StringComparison.OrdinalIgnoreCase));
            Names.Insert(0, Input.UserName);
        });
    }

    public void McLoginStart(LegacyLaunchTask<TData, ILegacyLaunchLoginResult> data) {
        McLaunchLog("登录加载已开始");
        string check = McLoginAble(data.Input);
        if (!string.IsNullOrEmpty(check)) throw new ArgumentException(check);
        switch ((LegacyLaunchLoginType)data.Input.TypeCode) {
            case LegacyLaunchLoginType.Ms: {
                var loader = host.MicrosoftLoader(); loader.WaitForExit((TMicrosoft)data.Input, McLoginLoader, data.IsForceRestarting); data.Output = loader.Output; break;
            }
            case LegacyLaunchLoginType.Legacy: {
                var loader = host.OfflineLoader(); loader.WaitForExit((TOffline)data.Input, McLoginLoader, data.IsForceRestarting); data.Output = loader.Output; break;
            }
            case LegacyLaunchLoginType.Auth: {
                var loader = host.ServerLoader(data.Input.TypeCode); loader.WaitForExit((TServer)data.Input, McLoginLoader, data.IsForceRestarting); data.Output = loader.Output; break;
            }
            default: throw new NullReferenceException("未获取登录加载器。");
        }
        host.Dispatch(host.RefreshLoginPage);
        McLaunchLog("登录加载已结束");
    }

}
