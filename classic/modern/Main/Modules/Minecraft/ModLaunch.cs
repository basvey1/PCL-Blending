using System;
using System.Collections;
using System.Collections.Concurrent;
using global::System.Collections.Generic;
using System.Collections.Generic;
using global::System.Diagnostics;
using System.Diagnostics;
using global::System.IO;
using System.IO;
using System.IO.Compression;
using global::System.Linq;
using System.Linq;
using System.Net;
using global::System.Net.Http;
using System.Net.Http;
using System.Runtime.CompilerServices;
using global::System.Text;
using System.Text;
using global::System.Threading;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using MeloongCore;
using MeloongCore.Extensions;
using MeloongCore.Wpf;
using MeloongCore.Wpf.Extensions;
using Microsoft.VisualBasic;
using Newtonsoft.Json;
using global::Newtonsoft.Json.Linq;
using Newtonsoft.Json.Linq;
using PCLCS;
using LaunchCore = global::PCLCS.LegacyLaunchEngine<global::PCL.ModMinecraft.McInstance, global::PCL.ModMinecraft.McInstance.McInstanceState, global::PCL.ModMinecraft.McInstanceCardType, global::PCL.ModLaunch.McLaunchOptions, global::PCL.ModLaunch.McLoginData, global::PCL.ModLaunch.McLoginServer, global::PCL.ModLaunch.McLoginMs, global::PCL.ModLaunch.McLoginLegacy, global::PCL.ModWatcher.Watcher>;
using LaunchHost = global::PCLCS.LegacyLaunchHost<global::PCL.ModMinecraft.McInstance, global::PCL.ModLaunch.McLaunchOptions, global::PCL.ModLaunch.McLoginData, global::PCL.ModLaunch.McLoginServer, global::PCL.ModLaunch.McLoginMs, global::PCL.ModLaunch.McLoginLegacy, global::PCL.ModWatcher.Watcher>;
using ThrottleDebounce;

namespace PCL
{

    // LF 原字段、嵌套类型及平台调用身份；完整启动／登录／参数／进程业务由 C# 实现维护。
    public static class ModLaunch
    {
        public static McLaunchOptions CurrentLaunchOptions { get => LauncherApplicationServices.LaunchOwner.Runtime.Options; set => LauncherApplicationServices.LaunchOwner.Runtime.Options = value; }
        public static ModLoader.LoaderTask<McLaunchOptions, object> McLaunchLoader { get => LauncherApplicationServices.LaunchOwner.Runtime.Task; set => LauncherApplicationServices.LaunchOwner.Runtime.Task = value; }
        public static ModLoader.LoaderCombo<object> McLaunchLoaderReal { get => LauncherApplicationServices.LaunchOwner.Runtime.Operation; set => LauncherApplicationServices.LaunchOwner.Runtime.Operation = value; }
        public static Process McLaunchProcess { get => LauncherApplicationServices.LaunchOwner.Runtime.Process; set => LauncherApplicationServices.LaunchOwner.Runtime.Process = value; }
        public static ModWatcher.Watcher McLaunchWatcher { get => LauncherApplicationServices.LaunchOwner.Runtime.Watcher; set => LauncherApplicationServices.LaunchOwner.Runtime.Watcher = value; }
        public static Java McLaunchJavaSelected { get => LauncherApplicationServices.LaunchOwner.Runtime.Java; set => LauncherApplicationServices.LaunchOwner.Runtime.Java = value; }
        private static string CanceledHint { get => LauncherApplicationServices.LaunchOwner.Runtime.CancellationHint; set => LauncherApplicationServices.LaunchOwner.Runtime.CancellationHint = value; }
        private static string McLaunchArgument { get => LauncherApplicationServices.LaunchOwner.Runtime.Arguments; set => LauncherApplicationServices.LaunchOwner.Runtime.Arguments = value; }
        private static Encoding McLaunchEncoding { get => LauncherApplicationServices.LaunchOwner.Runtime.Encoding; set => LauncherApplicationServices.LaunchOwner.Runtime.Encoding = value; }
        public static ModLoader.LoaderTask<McLoginData, McLoginResult> McLoginLoader { get => LauncherApplicationServices.AccountOwner.Runtime.Login; set => LauncherApplicationServices.AccountOwner.Runtime.Login = value; }
        public static ModLoader.LoaderTask<McLoginMs, McLoginResult> McLoginMsLoader { get => LauncherApplicationServices.AccountOwner.Runtime.Microsoft; set => LauncherApplicationServices.AccountOwner.Runtime.Microsoft = value; }
        public static ModLoader.LoaderTask<McLoginLegacy, McLoginResult> McLoginLegacyLoader { get => LauncherApplicationServices.AccountOwner.Runtime.Offline; set => LauncherApplicationServices.AccountOwner.Runtime.Offline = value; }
        public static ModLoader.LoaderTask<McLoginServer, McLoginResult> McLoginNideLoader { get => LauncherApplicationServices.AccountOwner.Runtime.Nide; set => LauncherApplicationServices.AccountOwner.Runtime.Nide = value; }
        public static ModLoader.LoaderTask<McLoginServer, McLoginResult> McLoginAuthLoader { get => LauncherApplicationServices.AccountOwner.Runtime.Auth; set => LauncherApplicationServices.AccountOwner.Runtime.Auth = value; }
        private static readonly bool ApplicationTasksInitialized = InitializeApplicationTasks();
        static ModLaunch() { _ = ApplicationTasksInitialized; }
        internal static void EnsureApplicationServicesInitialized() { }
        private static bool InitializeApplicationTasks()
        {
            McLaunchLoader = new("Loader Launch", McLaunchStart) { OnStateChanged = loader => McLaunchState((ModLoader.LoaderTask<McLaunchOptions, object>)loader) };
            McLoginLoader = new("登录", McLoginStart, McLoginInput, ThreadPriority.BelowNormal) { ReloadTimeout = 1, ProgressWeight = 15d, Block = false };
            McLoginMsLoader = new("Loader Login Ms", McLoginMsStart) { ReloadTimeout = 1 };
            McLoginLegacyLoader = new("Loader Login Legacy", McLoginLegacyStart);
            McLoginNideLoader = new("Loader Login Nide", McLoginServerStart) { ReloadTimeout = 1000 * 60 * 10 };
            McLoginAuthLoader = new("Loader Login Auth", McLoginServerStart) { ReloadTimeout = 1000 * 60 * 10 };
            return true;
        }
        private readonly static global::PCLCS.LegacyLaunchEngine<global::PCL.ModMinecraft.McInstance, global::PCL.ModMinecraft.McInstance.McInstanceState, global::PCL.ModMinecraft.McInstanceCardType, global::PCL.ModLaunch.McLaunchOptions, global::PCL.ModLaunch.McLoginData, global::PCL.ModLaunch.McLoginServer, global::PCL.ModLaunch.McLoginMs, global::PCL.ModLaunch.McLoginLegacy, global::PCL.ModWatcher.Watcher> Service = new global::PCLCS.LegacyLaunchEngine<global::PCL.ModMinecraft.McInstance, global::PCL.ModMinecraft.McInstance.McInstanceState, global::PCL.ModMinecraft.McInstanceCardType, global::PCL.ModLaunch.McLaunchOptions, global::PCL.ModLaunch.McLoginData, global::PCL.ModLaunch.McLoginServer, global::PCL.ModLaunch.McLoginMs, global::PCL.ModLaunch.McLoginLegacy, global::PCL.ModWatcher.Watcher>(global::PCL.ModLaunch.CreateLaunchHost());

        public enum McLoginType
        {
            Legacy = 0,
            Nide = 2,
            Auth = 3,
            Ms = 5
        }
        public struct McLoginResult
        {
            public global::System.String Name;
            public global::System.String Uuid;
            public global::System.String AccessToken;
            public global::System.String Type;
            public global::System.String ClientToken;
            public global::System.String ProfileJson;
        }
        public class McLaunchOptions : global::PCLCS.ILegacyLaunchOptions<global::PCL.ModMinecraft.McInstance>
        {
            /// <summary>
        /// 强制指定在启动后进入的服务器 IP。
        /// 默认值：Nothing。使用版本设置的值。
        /// </summary>
            public global::System.String ServerIp = (global::System.String)null;
            /// <summary>
        /// 将启动脚本保存到该地址，然后取消启动。这同时会改变启动时的提示等。
        /// 默认值：Nothing。不保存。
        /// </summary>
            public global::System.String SaveBatch = (global::System.String)null;
            /// <summary>
        /// 强行指定启动的 MC 版本。
        /// 默认值：Nothing。使用 McInstanceCurrent。
        /// </summary>
            public global::PCL.ModMinecraft.McInstance Instance = (global::PCL.ModMinecraft.McInstance)null;
            /// <summary>
        /// 额外的启动参数。
        /// </summary>
            public global::System.Collections.Generic.List<global::System.String> ExtraGameArgs = new global::System.Collections.Generic.List<global::System.String>();
            public global::System.String QuickPlayWorld = (global::System.String)null;
            internal bool KeepLauncherVisible;
            internal global::PCL.PersonalOptionsSession PersonalOptions;
            internal global::PCL.QuickPlaySession QuickPlay;
            internal global::System.String EnvironmentPoint;

            private string BridgeServerIp
            {
                get
                {
                    return this.ServerIp;
                }
                set
                {
                    this.ServerIp = value;
                }
            }

            string global::PCLCS.ILegacyLaunchOptions<global::PCL.ModMinecraft.McInstance>.ServerIp { get => this.BridgeServerIp; set => this.BridgeServerIp = value; }
            private string BridgeSaveBatch
            {
                get
                {
                    return this.SaveBatch;
                }
                set
                {
                    this.SaveBatch = value;
                }
            }

            string global::PCLCS.ILegacyLaunchOptions<global::PCL.ModMinecraft.McInstance>.SaveBatch { get => this.BridgeSaveBatch; set => this.BridgeSaveBatch = value; }
            private global::PCL.ModMinecraft.McInstance BridgeInstance
            {
                get
                {
                    return this.Instance;
                }
                set
                {
                    this.Instance = value;
                }
            }

            global::PCL.ModMinecraft.McInstance global::PCLCS.ILegacyLaunchOptions<global::PCL.ModMinecraft.McInstance>.Instance { get => this.BridgeInstance; set => this.BridgeInstance = value; }
            private global::System.Collections.Generic.List<global::System.String> BridgeExtraGameArgs
            {
                get
                {
                    return this.ExtraGameArgs;
                }
            }

            global::System.Collections.Generic.List<global::System.String> global::PCLCS.ILegacyLaunchOptions<global::PCL.ModMinecraft.McInstance>.ExtraGameArgs { get => this.BridgeExtraGameArgs; }
            private string BridgeQuickPlayWorld
            {
                get
                {
                    return this.QuickPlayWorld;
                }
                set
                {
                    this.QuickPlayWorld = value;
                }
            }

            string global::PCLCS.ILegacyLaunchOptions<global::PCL.ModMinecraft.McInstance>.QuickPlayWorld { get => this.BridgeQuickPlayWorld; set => this.BridgeQuickPlayWorld = value; }
            private string BridgeEnvironmentPoint
            {
                get
                {
                    return this.EnvironmentPoint;
                }
                set
                {
                    this.EnvironmentPoint = value;
                }
            }

            string global::PCLCS.ILegacyLaunchOptions<global::PCL.ModMinecraft.McInstance>.EnvironmentPoint { get => this.BridgeEnvironmentPoint; set => this.BridgeEnvironmentPoint = value; }
            private global::PCLCS.PersonalOptionsSessionData BridgePersonalOptions
            {
                get
                {
                    return this.PersonalOptions;
                }
                set
                {
                    this.PersonalOptions = (global::PCL.PersonalOptionsSession)value;
                }
            }

            global::PCLCS.PersonalOptionsSessionData global::PCLCS.ILegacyLaunchOptions<global::PCL.ModMinecraft.McInstance>.PersonalOptions { get => this.BridgePersonalOptions; set => this.BridgePersonalOptions = value; }
            private global::PCLCS.QuickPlaySessionData BridgeQuickPlay
            {
                get
                {
                    return this.QuickPlay;
                }
                set
                {
                    this.QuickPlay = (global::PCL.QuickPlaySession)value;
                }
            }

            global::PCLCS.QuickPlaySessionData global::PCLCS.ILegacyLaunchOptions<global::PCL.ModMinecraft.McInstance>.QuickPlay { get => this.BridgeQuickPlay; set => this.BridgeQuickPlay = value; }
        }

        public abstract class McLoginData : global::PCLCS.ILegacyLaunchLoginData
        {
            /// <summary>
        /// 登录方式。
        /// </summary>
            public global::PCL.ModLaunch.McLoginType Type;
            public override global::System.Boolean Equals(global::System.Object obj)
            {
                return global::PCLCS.LegacyLaunchIdentity.LoginEquals(this, obj);
            }
            private int BridgeTypeCode
            {
                get
                {
                    return (global::System.Int32)this.Type;
                }
            }

            int global::PCLCS.ILegacyLaunchLoginData.TypeCode { get => this.BridgeTypeCode; }
        }

        public class McLoginServer : global::PCL.ModLaunch.McLoginData, global::PCLCS.ILegacyLaunchServerData
        {
            internal SkinSiteCharacter? SkinSite;

            /// <summary>
        /// 登录用户名。
        /// </summary>
            public global::System.String UserName;
            /// <summary>
        /// 登录密码。
        /// </summary>
            public global::System.String Password;
            /// <summary>
        /// 登录服务器基础地址。
        /// </summary>
            public global::System.String BaseUrl;
            /// <summary>
        /// 登录所使用的标识符，目前只可能为 “Auth” 或 “Nide”，用于存储缓存等。
        /// </summary>
            public global::System.String Token;
            /// <summary>
        /// 登录方式的描述字符串，如 “正版”、“统一通行证”。
        /// </summary>
            public global::System.String Description;
            /// <summary>
        /// 是否在本次登录中强制要求玩家重新选择角色，目前仅对 Authlib-Injector 生效。
        /// </summary>
            public global::System.Boolean ForceReselectProfile = false;

            public McLoginServer(global::PCL.ModLaunch.McLoginType Type)
            {
                this.Type = Type;
            }
            public override global::System.Int32 GetHashCode()
            {
                int legacy = global::PCLCS.LegacyLaunchIdentity.ServerHash(this.UserName, this.Password, this.BaseUrl, this.Token, (global::System.Int32)this.Type);
                return SkinSite is null ? legacy : HashCode.Combine(legacy, SkinSite.Profile.Id, SkinSite.Account.AccessToken);
            }


            private string BridgeUserName
            {
                get
                {
                    return this.UserName;
                }
            }

            string global::PCLCS.ILegacyLaunchServerData.UserName { get => this.BridgeUserName; }
            private string BridgePassword
            {
                get
                {
                    return this.Password;
                }
            }

            string global::PCLCS.ILegacyLaunchServerData.Password { get => this.BridgePassword; }
            private string BridgeBaseUrl
            {
                get
                {
                    return this.BaseUrl;
                }
            }

            string global::PCLCS.ILegacyLaunchServerData.BaseUrl { get => this.BridgeBaseUrl; }
            private string BridgeToken
            {
                get
                {
                    return this.Token;
                }
            }

            string global::PCLCS.ILegacyLaunchServerData.Token { get => this.BridgeToken; }
            private string BridgeDescription
            {
                get
                {
                    return this.Description;
                }
            }

            string global::PCLCS.ILegacyLaunchServerData.Description { get => this.BridgeDescription; }
            private bool BridgeForceReselectProfile
            {
                get
                {
                    return this.ForceReselectProfile;
                }
            }

            bool global::PCLCS.ILegacyLaunchServerData.ForceReselectProfile { get => this.BridgeForceReselectProfile; }
        }

        public class McLoginMs : global::PCL.ModLaunch.McLoginData, global::PCLCS.ILegacyLaunchMicrosoftData
        {

            /// <summary>
        /// 缓存的 OAuth Refresh Token。若没有则为空字符串。
        /// </summary>
            public global::System.String OAuthRefreshToken = "";
            public global::System.String AccessToken = "";
            public global::System.String Uuid = "";
            public global::System.String UserName = "";
            public global::System.String ProfileJson = "";

            public McLoginMs()
            {
                this.Type = global::PCL.ModLaunch.McLoginType.Ms;
            }
            public override global::System.Int32 GetHashCode()
            {
                return global::PCLCS.LegacyLaunchIdentity.MicrosoftHash(this.OAuthRefreshToken, this.UserName);
            }

            private string BridgeOAuthRefreshToken
            {
                get
                {
                    return this.OAuthRefreshToken;
                }
            }

            string global::PCLCS.ILegacyLaunchMicrosoftData.OAuthRefreshToken { get => this.BridgeOAuthRefreshToken; }
            private string BridgeAccessToken
            {
                get
                {
                    return this.AccessToken;
                }
            }

            string global::PCLCS.ILegacyLaunchMicrosoftData.AccessToken { get => this.BridgeAccessToken; }
            private string BridgeUuid
            {
                get
                {
                    return this.Uuid;
                }
            }

            string global::PCLCS.ILegacyLaunchMicrosoftData.Uuid { get => this.BridgeUuid; }
            private string BridgeUserName
            {
                get
                {
                    return this.UserName;
                }
            }

            string global::PCLCS.ILegacyLaunchMicrosoftData.UserName { get => this.BridgeUserName; }
            private string BridgeProfileJson
            {
                get
                {
                    return this.ProfileJson;
                }
            }

            string global::PCLCS.ILegacyLaunchMicrosoftData.ProfileJson { get => this.BridgeProfileJson; }
        }

        public class McLoginLegacy : global::PCL.ModLaunch.McLoginData, global::PCLCS.ILegacyLaunchOfflineData
        {
            /// <summary>
        /// 登录用户名。
        /// </summary>
            public global::System.String UserName;
            /// <summary>
        /// 皮肤种类。
        /// </summary>
            public global::System.Int32 SkinType;
            /// <summary>
        /// 若采用正版皮肤，则为该皮肤名。
        /// </summary>
            public global::System.String SkinName;

            public McLoginLegacy()
            {
                this.Type = global::PCL.ModLaunch.McLoginType.Legacy;
            }
            public override global::System.Int32 GetHashCode()
            {
                return global::PCLCS.LegacyLaunchIdentity.OfflineHash(this.UserName, this.SkinType, this.SkinName, (global::System.Int32)this.Type);
            }

            private string BridgeUserName
            {
                get
                {
                    return this.UserName;
                }
            }

            string global::PCLCS.ILegacyLaunchOfflineData.UserName { get => this.BridgeUserName; }
            private int BridgeSkinType
            {
                get
                {
                    return this.SkinType;
                }
            }

            int global::PCLCS.ILegacyLaunchOfflineData.SkinType { get => this.BridgeSkinType; }
            private string BridgeSkinName
            {
                get
                {
                    return this.SkinName;
                }
            }

            string global::PCLCS.ILegacyLaunchOfflineData.SkinName { get => this.BridgeSkinName; }
        }

        private static LaunchHost CreateLaunchHost()
        {
            return new LaunchHost
            {
                ManagedMmcSteps = (instance, options) => MmcLaunch.CreateSteps(instance, options, java => McLaunchJavaSelected = java),
                Options = new Func<global::PCL.ModLaunch.McLaunchOptions>(() => global::PCL.ModLaunch.CurrentLaunchOptions),
                StoreOptions = new Action<global::PCL.ModLaunch.McLaunchOptions>(Value => global::PCL.ModLaunch.CurrentLaunchOptions = Value),
                SelectedInstance = LauncherApplicationServices.ReadLaunchInstance,
                StoreSelectedInstance = new Action<global::PCL.ModMinecraft.McInstance>(Value => global::PCL.ModMinecraft.McInstanceSelected = Value),
                CreateInstance = new Func<global::System.String, global::PCL.ModMinecraft.McInstance>(Name => new global::PCL.ModMinecraft.McInstance(Name)),
                SelectedFolder = new Func<global::System.String>(() => global::PCL.ModMinecraft.McFolderSelected),
                SelectedJava = new Func<global::PCLCS.Java>(() => global::PCL.ModLaunch.McLaunchJavaSelected),
                StoreSelectedJava = new Action<global::PCLCS.Java>(Value => global::PCL.ModLaunch.McLaunchJavaSelected = Value),
                Arguments = new Func<global::System.String>(() => global::PCL.ModLaunch.McLaunchArgument),
                StoreArguments = new Action<global::System.String>(Value => global::PCL.ModLaunch.McLaunchArgument = Value),
                CanceledHint = new Func<global::System.String>(() => global::PCL.ModLaunch.CanceledHint),
                StoreCanceledHint = new Action<global::System.String>(Value => global::PCL.ModLaunch.CanceledHint = Value),
                Encoding = new Func<global::System.Text.Encoding>(() => global::PCL.ModLaunch.McLaunchEncoding),
                StoreEncoding = new Action<global::System.Text.Encoding>(Value => global::PCL.ModLaunch.McLaunchEncoding = Value),
                StoreProcess = new Action<global::System.Diagnostics.Process>(Value => global::PCL.ModLaunch.McLaunchProcess = Value),
                StoreWatcher = new Action<global::PCL.ModWatcher.Watcher>(Value => global::PCL.ModLaunch.McLaunchWatcher = Value),
                ReadString = new Func<global::System.String, global::PCL.ModMinecraft.McInstance, global::System.String>((Key, Instance) => global::PCL.Settings.Get<string>(Key, Instance: Instance)),
                ReadInteger = (key, instance) => key switch
                {
                    "LoginType" => (int)Settings.Get<McLoginType>(key),
                    "LaunchArgumentVisible" when CurrentLaunchOptions?.KeepLauncherVisible == true => 5,
                    _ => Settings.Get<int>(key, Instance: instance)
                },
                ReadBoolean = new Func<global::System.String, global::PCL.ModMinecraft.McInstance, global::System.Boolean>((Key, Instance) => global::PCL.Settings.Get<bool>(Key, Instance: Instance)),
                WriteSetting = new Action<global::System.String, global::System.Object>((Key, Value) => global::PCL.Settings.Set(Key, Value)),
                ReadIni = new Func<global::System.String, global::System.String, global::System.String, global::System.String>((File, Key, DefaultValue) => global::PCL.ModBase.ReadIni(File, Key, DefaultValue)),
                WriteIni = new Action<global::System.String, global::System.String, global::System.String>((File, Key, Value) => global::PCL.ModBase.WriteIni(File, Key, Value)),
                ClearIniCache = global::PCL.ModBase.IniClearCache,
                AccountSnapshot = new Func<global::System.String, global::System.Collections.Generic.Dictionary<global::System.String, global::System.Object>>(Prefix => global::PCL.Settings.AccountSnapshot(Prefix)),
                SaveMicrosoftSession = new Action<global::System.Collections.Generic.IDictionary<global::System.String, global::System.Object>, global::System.String, global::System.Func<global::System.Boolean>>((Values, PreviousName, Canceled) => global::PCL.Settings.SaveMicrosoftSession(Values, PreviousName, Canceled)),
                UpdateLegacyNames = new Action<global::System.Action<global::System.Collections.Generic.List<global::System.String>>>(Change => global::PCL.Settings.UpdateLegacyNames(Change)),
                OnUiThread = new Func<global::System.Boolean>(() => global::PCL.ModBase.RunInUi()),
                Debug = new Func<global::System.Boolean>(() => global::PCL.ModBase.ModeDebug),
                ReleaseBuild = new Func<global::System.Boolean>(() => (global::PCL.ModBase.BuildType == global::PCL.ModBase.BuildTypes.Release)),
                IsGbkEncoding = new Func<global::System.Boolean>(() => global::PCL.ModBase.IsGBKEncoding),
                PackEnabled = new Func<global::System.Boolean>(() => global::PCL.ModModpackMode.Enabled),
                CleaningFiles = new Func<global::System.Boolean>(() => global::PCL.PageOtherTest.IsCleaningGameFiles),
                HasRunningMinecraft = new Func<global::System.Boolean>(() => global::PCL.ModWatcher.HasRunningMinecraft),
                PackAllowsInstance = new Func<global::System.String, global::System.Boolean>(Folder => global::PCL.ModModpackMode.AllowsInstance(Folder)),
                WorldBackupsBusy = new Func<global::System.Boolean>(() => global::PCL.WorldBackups.IsBusy),
                WorldBackupsUiBusy = new Func<global::System.Boolean>(() => global::PCL.WorldBackupsUi.IsBusy),
                ClonerUiBusy = new Func<global::System.Boolean>(() => global::PCL.InstanceClonerUi.IsBusy),
                HistoryUiBusy = new Func<global::System.Boolean>(() => global::PCL.EnvironmentHistoryUi.IsBusy),
                ModpackUpdating = new Func<global::System.Boolean>(() => global::PCL.ModpackUpdateFlow.IsUpdating),
                InstanceLocked = new Func<global::PCL.ModMinecraft.McInstance, global::System.Boolean>(Instance => global::PCL.ModMinecraft.McInstanceLock.IsLocked(Instance)),
                PendingChanges = new Func<global::System.String, global::System.Int32>(Folder => global::PCL.ModpackUpdate.Pending(Folder).Count),
                AcquireInstance = new Func<global::MeloongCore.IWorker, global::System.String, global::System.Boolean>((Worker, Folder) => global::PCL.ModMinecraft.McInstanceLock.TryAcquire(Worker, Folder)),
                Dispatch = new Action<global::System.Action>(Work => global::PCL.ModBase.RunInUi(Work)),
                DispatchWait = new Action<global::System.Action>(Work => global::PCL.ModBase.RunInUiWait(Work)),
                NewThread = new Action<global::System.Action, global::System.String>((Work, Name) => global::PCL.ModBase.RunInNewThread(Work, Name)),
                RefreshButtons = new Action(() => global::PCL.ModMain.FrmLaunchLeft.RefreshButtonsUI()),
                RefreshPageAfterSwitch = new Action(() => global::PCL.ModMain.FrmLaunchLeft.RefreshPage(false, false)),
                AprilGiveup = new Action(() => global::PCL.ModMain.FrmMain.AprilGiveup()),
                RemoveInstanceSelectionPage = global::PCL.ModLaunch.RemoveInstanceSelectionPage,
                OpenLaunchLog = MinecraftLaunchLogWindow.Open,
                LoginPage = new Action(() => global::PCL.ModMain.FrmLaunchLeft.PageChangeToLogin()),
                ClearLaunchLog = new Action(() => global::PCL.ModMain.FrmLaunchRight.LabLog.Text = ""),
                LaunchingPage = new Action(() => global::PCL.ModMain.FrmLaunchLeft.PageChangeToLaunching()),
                RefreshLaunching = () => ModMain.FrmLaunchLeft?.RequestLaunchingRefresh(),
                RefreshRecentVisibility = new Action(() => global::PCL.ModMain.FrmLaunchRight?.UpdateRecentWorldVisibility()),
                RefreshLoginPage = new Action(() => global::PCL.ModMain.FrmLaunchLeft.RefreshPage(true, false)),
                RefreshRecentWorlds = new Action(() => global::PCL.ModMain.FrmLaunchRight?.RefreshRecentWorlds()),
                RefreshKeybindings = global::PCL.ModLaunch.RefreshVisibleKeybindings,
                AppendLog = new Action<global::System.String>(Text => global::PCL.ModMain.FrmLaunchRight.LabLog.AppendText(Text)),
                Hint = global::PCL.ModLaunch.PublishLaunchHint,
                Message = global::PCL.ModLaunch.ShowLaunchMessage,
                OpenWebsite = global::PCL.ModBase.OpenWebsite,
                OpenExplorer = new Action<global::System.String>(Address => global::PCL.ModBase.OpenExplorer(Address)),
                CurrentLoginValidation = global::PCL.ModLaunch.CurrentLoginValidation,
                LoginValidation = global::PCL.ModLaunch.ValidateLoginData,
                LoginInput = global::PCL.ModLaunch.ReadLoginInput,
                DeviceLoginPrompt = global::PCL.ModLaunch.CreateDevicePrompt,
                Request = global::PCL.ModLaunch.SendLaunchRequest,
                OAuthClientId = new Func<global::System.String>(() => global::PCL.ModSecret.OAuthClientId),
                TempFolder = new Func<global::System.String>(() => global::PCL.ModBase.PathTemp),
                PureFolder = new Func<global::System.String>(() => global::PCL.ModBase.PathPure.Value),
                ExecutablePath = new Func<global::System.String>(() => global::PCL.ModBase.PathExe),
                OsDrive = new Func<global::System.String>(() => global::PCL.ModBase.OsDrive),
                VersionDisplay = new Func<global::System.String>(() => global::PCL.ModBase.VersionDisplay),
                VersionCode = new Func<global::System.String>(() => (global::PCL.ModBase.VersionCode).ToString()),
                Dpi = new Func<global::System.Double>(() => global::PCL.ModBase.DPI),
                LauncherSize = global::PCL.ModLaunch.LauncherPixelSize,
                AvailablePhysicalMemory = new Func<global::System.UInt64>(() => global::PCL.My.MyWpfExtension.Computer.Info.AvailablePhysicalMemory),
                RamGb = new Func<global::PCL.ModMinecraft.McInstance, global::System.Double>(Instance => global::PCL.PageInstanceSetup.GetRam(Instance)),
                IsAdmin = new Func<global::System.Boolean>(() => global::MeloongCore.WindowsUtils.HasAdminRole()),
                SetGpuPreference = global::PCL.ModMain.SetGPUPreference,
                RunAdminTaskDone = new Func<global::System.String, global::System.Boolean>(Arguments => ((global::PCL.ModBase.RunAsAdmin(Arguments)) == (global::System.Int32)(global::PCL.ModBase.ProcessReturnValues.TaskDone))),
                StartProcess = new Func<global::System.Diagnostics.ProcessStartInfo, global::System.Diagnostics.Process>(Info => global::PCL.ModBase.StartProcess(Info)),
                PrepareLocalSkin = LocalSkinLaunchSupport.PrepareNative,
                ArgumentReplace = new Func<global::System.String, global::System.Boolean, global::System.String>((Text, ReplaceTime) => global::PCL.ModMain.ArgumentReplace(Text, ReplaceTime: ReplaceTime)),
                FilterAccessToken = global::PCL.ModMinecraft.FilterAccessToken,
                FilterUserName = global::PCL.ModMinecraft.FilterUserName,
                Libraries = new Func<global::PCL.ModMinecraft.McInstance, global::System.Boolean, global::System.Collections.Generic.IEnumerable<global::PCLCS.LegacyMinecraftLibrary>>((Instance, MainJar) => global::PCL.ModMinecraft.McLibListGet(Instance, MainJar)),
                JsonRuleCheck = global::PCL.ModMinecraft.McJsonRuleCheck,
                LibrariesForX86 = ModMinecraft.McLibListGetForX86,
                JsonRuleCheckForX86 = ModMinecraft.McJsonRuleCheckForX86,
                PrepareX86Libraries = PrepareX86Libraries,
                AssetsIndexName = global::PCL.ModMinecraft.McAssetsGetIndexName,
                CreateLauncherProfiles = global::PCL.ModMinecraft.McFolderLauncherProfilesJsonCreate,
                SelectJava = new Func<global::PCL.ModMinecraft.McInstance, global::System.Boolean, global::System.Threading.CancellationToken, global::MeloongCore.ProgressProvider, global::PCLCS.Java>((Instance, Fix, Token, Progress) => global::PCL.ModJava.SelectOrDownloadJava(Instance, Fix, Token, Progress)),
                JavaRequirement = new Func<global::PCL.ModMinecraft.McInstance, global::MeloongCore.ValueRange<global::System.Version>>(Instance => global::PCL.ModJava.GetJavaRequirement(Instance).Range),
                LaunchLoader = new Func<global::PCLCS.LegacyLaunchTask<global::PCL.ModLaunch.McLaunchOptions, global::System.Object>>(() => TaskPort(global::PCL.ModLaunch.McLaunchLoader)),
                LoginLoader = new Func<global::PCLCS.LegacyLaunchTask<global::PCL.ModLaunch.McLoginData, global::PCLCS.ILegacyLaunchLoginResult>>(() => LoginPort(global::PCL.ModLaunch.McLoginLoader)),
                MicrosoftLoader = new Func<global::PCLCS.LegacyLaunchTask<global::PCL.ModLaunch.McLoginMs, global::PCLCS.ILegacyLaunchLoginResult>>(() => LoginPort(global::PCL.ModLaunch.McLoginMsLoader)),
                OfflineLoader = new Func<global::PCLCS.LegacyLaunchTask<global::PCL.ModLaunch.McLoginLegacy, global::PCLCS.ILegacyLaunchLoginResult>>(() => LoginPort(global::PCL.ModLaunch.McLoginLegacyLoader)),
                ServerLoader = new Func<global::System.Int32, global::PCLCS.LegacyLaunchTask<global::PCL.ModLaunch.McLoginServer, global::PCLCS.ILegacyLaunchLoginResult>>(Kind => LoginPort(((Kind) == (((global::System.Int32)global::PCL.ModLaunch.McLoginType.Nide))) ? (global::PCL.ModLaunch.McLoginNideLoader) : (global::PCL.ModLaunch.McLoginAuthLoader))),
                ClientFix = global::PCL.ModLaunch.ClientFixStep,
                CreateCombo = global::PCL.ModLaunch.CreateLaunchCombo,
                StoreLaunchOperation = new Action<global::PCLCS.LegacyLaunchOperation>(Operation => global::PCL.ModLaunch.McLaunchLoaderReal = (global::PCL.ModLoader.LoaderCombo<global::System.Object>)Operation.Source),
                AddTaskbar = new Action<global::PCLCS.LegacyLaunchOperation>(Operation => global::PCL.ModLoader.LoaderTaskbarAdd((global::PCL.ModLoader.LoaderCombo<global::System.Object>)Operation.Source)),
                DependencyContext = global::PCL.ModLaunch.DependencyContext,
                ConfirmDependencies = global::PCL.ModLaunch.ConfirmDependencies,
                OpenMods = global::PCL.ModLaunch.OpenDependencyMods,
                MemoryOptimize = new Action(() => global::PCL.PageOtherTest.MemoryOptimize(false)),
                RandomInteger = global::PCL.ModBase.RandomInteger,
                RecoverWorlds = new Action<global::System.String, global::System.Threading.CancellationToken>((Folder, Token) => global::PCL.WorldBackups.RecoverBeforeLaunch(Folder, Token)),
                PreparePersonal = new Func<global::PCL.ModMinecraft.McInstance, global::PCLCS.PersonalOptionsSessionData>(Instance => global::PCL.PersonalGameSettings.Prepare(Instance)),
                TrackPersonal = new Action<global::PCLCS.PersonalOptionsSessionData, global::System.Diagnostics.Process>((Session, Game) => global::PCL.PersonalGameSettings.Track((global::PCL.PersonalOptionsSession)Session, Game)),
                FinishPersonal = new Action<global::PCLCS.PersonalOptionsSessionData>(Session => global::PCL.PersonalGameSettings.Finish((global::PCL.PersonalOptionsSession)Session)),
                PrepareQuickPlay = new Func<global::PCL.ModMinecraft.McInstance, global::System.String, global::System.Collections.Generic.List<global::System.String>, global::System.Boolean, global::PCLCS.QuickPlaySessionData>((Instance, Identifier, Arguments, SaveBatch) => global::PCL.QuickPlayWorlds.Prepare(Instance, Identifier, Arguments, SaveBatch)),
                TrackQuickPlay = new Action<global::PCLCS.QuickPlaySessionData, global::System.Diagnostics.Process>((Session, Game) => global::PCL.QuickPlayWorlds.Track((global::PCL.QuickPlaySession)Session, Game)),
                FinishQuickPlay = new Action<global::PCLCS.QuickPlaySessionData>(Session => global::PCL.QuickPlayWorlds.Finish((global::PCL.QuickPlaySession)Session)),
                TrackWorlds = new Action<global::PCL.ModMinecraft.McInstance, global::System.Diagnostics.Process>((Instance, Game) => global::PCL.WorldBackups.Track(Instance, Game)),
                CaptureEnvironment = new Func<global::PCL.ModMinecraft.McInstance, global::System.String, global::System.Threading.CancellationToken, global::System.String>((Instance, Reason, Token) => global::PCL.EnvironmentHistory.CaptureAutomatic(Instance, Reason, Token)),
                CreateWatcher = new Func<global::PCLCS.LegacyLaunchTask<global::System.Diagnostics.Process, global::System.Int32>, global::PCL.ModMinecraft.McInstance, global::System.String, global::System.Action<global::System.Diagnostics.Process>, global::System.Action, global::System.String, global::PCL.ModWatcher.Watcher>((Loader, Instance, Title, BeforeMonitor, Stopped, Point) => new global::PCL.ModWatcher.Watcher((global::PCL.ModLoader.LoaderTask<global::System.Diagnostics.Process, global::System.Int32>)Loader.Source, Instance, Title, BeforeMonitor, Stopped, Point)),
                WatcherState = new Func<global::PCL.ModWatcher.Watcher, global::System.Int32>(Value => (global::System.Int32)Value.State),
                WaitForWatcherStartup = (value, milliseconds) => (int)value.WaitForStartupState(milliseconds),
                MusicPause = new Func<global::System.Boolean>(() => global::PCL.ModMusic.MusicPause()),
                MusicResume = new Func<global::System.Boolean>(() => global::PCL.ModMusic.MusicResume()),
                EndProgram = new Action(() => global::PCL.ModMain.FrmMain.EndProgram(false)),
                HideLauncher = new Action(() => global::PCL.ModMain.FrmMain.Hidden = true),
                MinimizeLauncher = new Action(() => global::PCL.ModMain.FrmMain.WindowState = global::System.Windows.WindowState.Minimized),
            };
        }

        private static void FillPort(global::PCLCS.LegacyLaunchTaskPort Port, global::PCL.ModLoader.LoaderBase Raw, global::System.Func<global::System.Boolean> ForceRestarting = null, global::System.Func<global::System.Boolean> Canceled = null, global::System.Func<global::System.Threading.Thread, global::System.Boolean> CanceledWithThread = null)
        {
            Port.Source = Raw;
            Port.ReadState = new Func<global::PCLCS.LegacyLaunchState>(() => ((global::PCLCS.LegacyLaunchState)(((global::System.Int32)Raw.State))));
            Port.WriteState = new Action<global::PCLCS.LegacyLaunchState>(Value => Raw.State = ((global::PCL.ModBase.LoadState)(((global::System.Int32)Value))));
            Port.ReadError = new Func<global::System.Exception>(() => Raw.Error);
            Port.ReadCanceled = (Canceled) ?? (() => (Raw.State == global::PCL.ModBase.LoadState.Canceled));
            Port.ReadForceRestarting = (ForceRestarting) ?? (() => false);
            Port.CanceledWithThread = (CanceledWithThread) ?? (Worker => (Raw.State == global::PCL.ModBase.LoadState.Canceled));
            Port.ReadProgress = new Func<global::System.Double>(() => Raw.Progress);
            Port.WriteProgress = new Action<global::System.Double>(Value => Raw.Progress = Value);
            Port.CreateCancellationToken = new Func<global::System.Threading.CancellationToken>(() => Raw.CreateCancellationToken());
            Port.CreateSyncProgressProvider = new Func<global::MeloongCore.ProgressProvider>(() => Raw.CreateSyncProgressProvider());
            Port.Cancel = new Action(() => Raw.Cancel());
            Port.CancelParent = new Action(() => Raw.Parent.Cancel());
        }
        private static global::PCLCS.LegacyLaunchTask<TInput, TOutput> TaskPort<TInput, TOutput>(global::PCL.ModLoader.LoaderTask<TInput, TOutput> Raw)
        {
            var Port = new global::PCLCS.LegacyLaunchTask<TInput, TOutput>()
            {
                ReadInput = new Func<TInput>(() => Raw.Input),
                ReadOutput = new Func<TOutput>(() => Raw.Output),
                WriteOutput = new Action<TOutput>(Value => Raw.Output = Value),
                StartWithInput = new Action<TInput, global::System.Boolean>((Input, Force) => Raw.Start(Input, Force)),
                Wait = new Action<TInput, global::PCLCS.LegacyLaunchTaskPort, global::System.Boolean, global::System.Threading.CancellationToken, global::MeloongCore.ProgressProvider>((Input, ProgressSource, Force, Token, Progress) => Raw.WaitForExit(Input, ProgressSource is null ? (global::PCL.ModLoader.LoaderBase)(null) : (((global::PCL.ModLoader.LoaderBase)ProgressSource.Source)), Force, Token, Progress))
            };
            global::PCL.ModLaunch.FillPort(Port, Raw, () => Raw.IsForceRestarting, () => Raw.IsCanceled, Worker => Raw.IsCanceledWithThread(Worker));
            return Port;
        }
        private static global::PCLCS.LegacyLaunchTask<TInput, global::PCLCS.ILegacyLaunchLoginResult> LoginPort<TInput>(global::PCL.ModLoader.LoaderTask<TInput, global::PCL.ModLaunch.McLoginResult> Raw)
        {
            var Result = new global::PCLCS.LegacyLaunchLoginResultPort()
            {
                ReadName = new Func<global::System.String>(() => Raw.Output.Name),
                WriteName = new Action<global::System.String>(Value => Raw.Output.Name = Value),
                ReadUuid = new Func<global::System.String>(() => Raw.Output.Uuid),
                WriteUuid = new Action<global::System.String>(Value => Raw.Output.Uuid = Value),
                ReadAccessToken = new Func<global::System.String>(() => Raw.Output.AccessToken),
                WriteAccessToken = new Action<global::System.String>(Value => Raw.Output.AccessToken = Value),
                ReadType = new Func<global::System.String>(() => Raw.Output.Type),
                WriteType = new Action<global::System.String>(Value => Raw.Output.Type = Value),
                ReadClientToken = new Func<global::System.String>(() => Raw.Output.ClientToken),
                WriteClientToken = new Action<global::System.String>(Value => Raw.Output.ClientToken = Value),
                ReadProfileJson = new Func<global::System.String>(() => Raw.Output.ProfileJson),
                WriteProfileJson = new Action<global::System.String>(Value => Raw.Output.ProfileJson = Value)
            };
            var Port = new global::PCLCS.LegacyLaunchTask<TInput, global::PCLCS.ILegacyLaunchLoginResult>()
            {
                ReadInput = new Func<TInput>(() => Raw.Input),
                ReadOutput = new Func<global::PCLCS.ILegacyLaunchLoginResult>(() => Result),
                WriteOutput = new Action<global::PCLCS.ILegacyLaunchLoginResult>(Value => Raw.Output = new global::PCL.ModLaunch.McLoginResult()
                {
                    Name = Value.Name,
                    Uuid = Value.Uuid,
                    AccessToken = Value.AccessToken,
                    Type = Value.Type,
                    ClientToken = Value.ClientToken,
                    ProfileJson = Value.ProfileJson
                }),
                StartWithInput = new Action<TInput, global::System.Boolean>((Input, Force) => Raw.Start(Input, Force)),
                Wait = new Action<TInput, global::PCLCS.LegacyLaunchTaskPort, global::System.Boolean, global::System.Threading.CancellationToken, global::MeloongCore.ProgressProvider>((Input, ProgressSource, Force, Token, Progress) => Raw.WaitForExit(Input, ProgressSource is null ? (global::PCL.ModLoader.LoaderBase)(null) : (((global::PCL.ModLoader.LoaderBase)ProgressSource.Source)), Force, Token, Progress))
            };
            global::PCL.ModLaunch.FillPort(Port, Raw, () => Raw.IsForceRestarting, () => Raw.IsCanceled, Worker => Raw.IsCanceledWithThread(Worker));
            return Port;
        }
        private static global::PCLCS.LegacyLaunchOperation OperationPort<TInput>(global::PCL.ModLoader.LoaderCombo<TInput> Raw)
        {
            var Port = new global::PCLCS.LegacyLaunchOperation() { Start = new Action(() => Raw.Start()) };
            global::PCL.ModLaunch.FillPort(Port, Raw);
            return Port;
        }
        private static void PrepareX86Libraries(ModMinecraft.McInstance instance, System.Threading.CancellationToken token)
        {
            var checkedByClientFix = ModMinecraft.McLibListGet(instance, false).Select(library => library.LocalPath)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var extra = ModMinecraft.McLibListGetForX86(instance, false)
                .Where(library => !checkedByClientFix.Contains(library.LocalPath)).ToList();
            if (extra.Count == 0) return;
            token.ThrowIfCancellationRequested();
            var download = new ModNet.LoaderDownload("补全 32 位 Java 支持库", ModMinecraft.McLibNetFilesFromTokens(extra));
            try { download.WaitForExit(c: token); }
            finally { download.Cancel(); }
        }

        private static global::PCLCS.LegacyLaunchStep ClientFixStep(global::PCL.ModMinecraft.McInstance Instance)
        {
            return new global::PCLCS.LegacyLaunchExistingStep() { Name = "补全文件", Task = OperationPort(new global::PCL.ModLoader.LoaderCombo<global::System.String>("补全文件", (global::System.Collections.Generic.IEnumerable<global::PCL.ModLoader.LoaderBase>)global::PCL.ModDownload.DlClientFix(Instance, false, true))), PreserveMetadata = false };
        }
        private static global::PCLCS.LegacyLaunchOperation CreateLaunchCombo(global::System.String Name, global::System.Collections.Generic.IList<global::PCLCS.LegacyLaunchStep> Steps)
        {
            var Children = new global::System.Collections.Generic.List<global::PCL.ModLoader.LoaderBase>();
            foreach (var Step in Steps)
            {
                global::PCL.ModLoader.LoaderBase Raw;
                if (Step is global::PCLCS.LegacyLaunchExistingStep)
                {
                    Raw = (global::PCL.ModLoader.LoaderBase)((global::PCLCS.LegacyLaunchExistingStep)Step).Task.Source;
                    if (((global::PCLCS.LegacyLaunchExistingStep)Step).PreserveMetadata)
                    {
                        Children.Add(Raw);
                        continue;
                    }
                }
                else if (Step is global::PCLCS.LegacyLaunchIntStep)
                {
                    var Work = ((global::PCLCS.LegacyLaunchIntStep)Step).Work;
                    Raw = new global::PCL.ModLoader.LoaderTask<global::System.Int32, global::System.Int32>(Step.Name, Task => Work(TaskPort(Task))) { InterruptOnCancel = Step.InterruptOnCancel };
                }
                else if (Step is global::PCLCS.LegacyLaunchStringStep)
                {
                    var Work = ((global::PCLCS.LegacyLaunchStringStep)Step).Work;
                    Raw = new global::PCL.ModLoader.LoaderTask<global::System.String, global::System.Int32>(Step.Name, Task => Work(TaskPort(Task))) { InterruptOnCancel = Step.InterruptOnCancel };
                }
                else if (Step is global::PCLCS.LegacyLaunchProcessStep)
                {
                    var Work = ((global::PCLCS.LegacyLaunchProcessStep)Step).Work;
                    Raw = new global::PCL.ModLoader.LoaderTask<global::System.Int32, global::System.Diagnostics.Process>(Step.Name, Task => Work(TaskPort(Task))) { InterruptOnCancel = Step.InterruptOnCancel };
                }
                else if (Step is global::PCLCS.LegacyLaunchWaitStep)
                {
                    var Work = ((global::PCLCS.LegacyLaunchWaitStep)Step).Work;
                    Raw = new global::PCL.ModLoader.LoaderTask<global::System.Diagnostics.Process, global::System.Int32>(Step.Name, Task => Work(TaskPort(Task))) { InterruptOnCancel = Step.InterruptOnCancel };
                }
                else
                {
                    throw new global::System.InvalidOperationException("未知启动步骤类型：" + Step.GetType().FullName);
                }
                Raw.ProgressWeight = Step.ProgressWeight;
                Raw.Block = Step.Block;
                Raw.Show = Step.Show;
                Children.Add(Raw);
            }
            return OperationPort(new global::PCL.ModLoader.LoaderCombo<global::System.Object>(Name, (global::System.Collections.Generic.IEnumerable<global::PCL.ModLoader.LoaderBase>)Children) { Show = false });
        }

        private static void RemoveInstanceSelectionPage()
        {
            global::PCL.ModMain.FrmMain.PageStack = global::PCL.ModMain.FrmMain.PageStack.Where(Page => (Page.Page != global::PCL.FormMain.PageType.InstanceSelect)).ToList();
        }
        private static void RefreshVisibleKeybindings()
        {
            if (global::PCL.ModMain.FrmMain?.PageRight is global::PCL.PageInstanceKeybindings)
                ((global::PCL.PageInstanceKeybindings)global::PCL.ModMain.FrmMain.PageRight).RefreshBindings();
        }
        private static void PublishLaunchHint(global::System.String Text, global::PCLCS.LegacyLaunchHint Kind)
        {
            switch (Kind)
            {
                case global::PCLCS.LegacyLaunchHint.Red:
                    {
                        global::PCL.ModMain.Hint(Text, global::PCL.ModMain.HintType.Red);
                        break;
                    }
                case global::PCLCS.LegacyLaunchHint.Green:
                    {
                        global::PCL.ModMain.Hint(Text, global::PCL.ModMain.HintType.Green);
                        break;
                    }
                case global::PCLCS.LegacyLaunchHint.Blue:
                    {
                        global::PCL.ModMain.Hint(Text, global::PCL.ModMain.HintType.Blue);
                        break;
                    }

                default:
                    {
                        global::PCL.ModMain.Hint(Text);
                        break;
                    }
            }
        }
        private static global::System.Int32 ShowLaunchMessage(global::PCLCS.LegacyLaunchMessage Message)
        {
            return global::PCL.ModMain.MyMsgBox(Message.Text, Message.Title, Message.Button1, Message.Button2, Message.Button3, IsWarn: Message.IsWarn, HighLight: Message.HighLight, ForceWait: Message.ForceWait, Button1Action: Message.Button1Action, Button2Action: Message.Button2Action, Button3Action: Message.Button3Action);
        }
        private static global::System.String CurrentLoginValidation(global::System.Int32 Kind)
        {
            switch (((global::PCL.ModLaunch.McLoginType)(Kind)))
            {
                case global::PCL.ModLaunch.McLoginType.Ms:
                    {
                        return global::PCL.ModMain.FrmLoginMs.IsVaild();
                    }
                case global::PCL.ModLaunch.McLoginType.Legacy:
                    {
                        return global::PCL.ModMain.FrmLoginLegacy.IsVaild();
                    }
                case global::PCL.ModLaunch.McLoginType.Nide:
                    return "请在账号页重新选择登录方式。";
                case global::PCL.ModLaunch.McLoginType.Auth:
                    {
                        return GlassSkinSites.CurrentForLaunch() is not null ? "" : "请先在账号页选择外置登录角色。";
                    }

                default:
                    {
                        return "未知的登录方式";
                    }
            }
        }
        private static global::System.String ValidateLoginData(global::System.Int32 Kind, global::PCL.ModLaunch.McLoginData Data)
        {
            switch (((global::PCL.ModLaunch.McLoginType)(Kind)))
            {
                case global::PCL.ModLaunch.McLoginType.Ms:
                    {
                        return global::PCL.PageLoginMs.IsVaild((global::PCL.ModLaunch.McLoginMs)Data);
                    }
                case global::PCL.ModLaunch.McLoginType.Legacy:
                    {
                        return global::PCL.PageLoginLegacy.IsVaild((global::PCL.ModLaunch.McLoginLegacy)Data);
                    }
                case global::PCL.ModLaunch.McLoginType.Nide:
                    return "请在账号页重新选择登录方式。";
                case global::PCL.ModLaunch.McLoginType.Auth:
                    {
                        var login = (McLoginServer)Data;
                        return login.SkinSite is not null ? "" : "请先在账号页选择外置登录角色。";
                    }

                default:
                    {
                        return "未知的登录方式";
                    }
            }
        }
        private static global::PCL.ModLaunch.McLoginData ReadLoginInput(global::System.Int32 Kind, global::System.Boolean Skin)
        {
            switch (((global::PCL.ModLaunch.McLoginType)(Kind)))
            {
                case global::PCL.ModLaunch.McLoginType.Legacy:
                    {
                        return global::PCL.PageLoginLegacy.GetLoginData();
                    }
                case global::PCL.ModLaunch.McLoginType.Ms:
                    {
                        return (Skin) ? (global::PCL.PageLoginMsSkin.GetLoginData()) : (global::PCL.PageLoginMs.GetLoginData());
                    }
                case global::PCL.ModLaunch.McLoginType.Auth:
                    {
                        if (GlassSkinSites.CurrentForLaunch() is { } character) {
                            return new McLoginServer(McLoginType.Auth) {
                                SkinSite = character, Token = "Auth", UserName = character.Account.Username,
                                BaseUrl = global::PCLCS.AuthlibEndpoint.ForServer(character.Site.Server), Description = "外置登录"
                            };
                        }
                        return new McLoginServer(McLoginType.Auth) { Token = "Auth", Description = "外置登录" };
                    }

                default:
                    {
                        return (global::PCL.ModLaunch.McLoginData)null;
                    }
            }
        }
        private static global::System.Func<global::PCLCS.LegacyLaunchDeviceResult> CreateDevicePrompt(global::Newtonsoft.Json.Linq.JObject Prepared)
        {
            var Converter = new global::PCL.ModMain.MyMsgBoxConverter() { Content = Prepared, ForceWait = true, Type = global::PCL.ModMain.MyMsgBoxType.Login };
            global::PCL.ModMain.WaitingMyMsgBox.Enqueue(Converter);
            return new Func<global::PCLCS.LegacyLaunchDeviceResult>(() =>
                {
                    var Result = Converter.Result;
                    if (Result is null)
                        return (global::PCLCS.LegacyLaunchDeviceResult)null;
                    if (Result is global::PCL.ModBase.RestartException)
                        return new global::PCLCS.LegacyLaunchDeviceResult() { Kind = global::PCLCS.LegacyLaunchDeviceResultKind.Restart };
                    if (Result is global::System.Exception)
                        return new global::PCLCS.LegacyLaunchDeviceResult() { Kind = global::PCLCS.LegacyLaunchDeviceResultKind.Error, Error = (global::System.Exception)Result };
                    global::System.String[] Tokens = (string[])Result;
                    return new global::PCLCS.LegacyLaunchDeviceResult() { Kind = global::PCLCS.LegacyLaunchDeviceResultKind.Tokens, AccessToken = Tokens[0], RefreshToken = Tokens[1] };
                });
        }
        private static global::System.String SendLaunchRequest(global::PCLCS.LegacyLaunchRequest Request)
        {
            if ((Request.Kind == global::PCLCS.LegacyLaunchRequestKind.Multiple))
            {
                return global::PCL.ModNet.NetRequestByClientMultiple(Request.Url, Request.Method, ThreadCount: Request.ThreadCount.GetValueOrDefault(3), Content: Request.Content, ContentType: Request.ContentType, Headers: Request.Headers, RequireJson: Request.RequireJson, Encoding: Request.Encoding);
            }
            return global::PCL.ModNet.NetRequestByClientRetry(Request.Url, Request.Method, Content: Request.Content, ContentType: Request.ContentType, Headers: Request.Headers, RequireJson: Request.RequireJson, Encoding: Request.Encoding);
        }
        private static global::PCLCS.LegacyLaunchSize LauncherPixelSize()
        {
            return new global::PCLCS.LegacyLaunchSize(global::PCL.ModBase.GetPixelSize(global::PCL.ModMain.FrmMain.PanForm.ActualWidth), global::PCL.ModBase.GetPixelSize(global::PCL.ModMain.FrmMain.PanForm.ActualHeight));
        }
        private static global::PCLCS.LegacyLaunchDependencyContext DependencyContext(global::PCL.ModMinecraft.McInstance Instance, global::System.String JavaVersion, global::System.String ModsFolder)
        {
            var Context = global::PCL.ModDependencyInspector.ContextForInstance(Instance, JavaVersion);
            return new global::PCLCS.LegacyLaunchDependencyContext() { Inspect = Token =>
            {
                var origin = PackDependencyOrigin.Read(Instance.PathVersion, Instance.PathIndie, ModModpackMode.Enabled,
                    ModpackUpdate.ReadManifest, ModpackUpdate.DigestForInspection, Token);
                // A pack's content hash can change without a size/mtime change. Its graph
                // must describe the same actual files as the fresh provenance snapshot.
                var report = origin.IsPack ? ModDependencyInspector.ScanRaw(ModsFolder, Context, Token, true) :
                    ModDependencyInspector.Inspect(ModsFolder, Context, Token);
                report.PackOrigin = origin;
                if (!origin.IsPack || origin.Files.Any(file => file.LocalRelative is not null && origin.ChangedForLaunch(file)))
                    ModDependencyOnline.Enrich(report, ModsFolder, Token, new ModDependencyOnline.LookupOptions {
                        ComparePlatformDependencies = true, MaxSearchFiles = 0, MaxFiles = 512
                    });
                Token.ThrowIfCancellationRequested();
                return DependencyReport(ModsFolder, report, Token);
            } };
        }
        private static global::PCLCS.LegacyLaunchDependencyReport DependencyReport(global::System.String Folder, global::PCL.ModDependencyInspector.InspectionReport Report, CancellationToken token)
        {
            global::PCL.ModBase.RunInUi(() => global::PCL.ModMain.FrmInstanceMod?.ApplyLoaderWarnings());
            var shown = ModDependencyInspector.ProjectLaunchReport(Report, token);
            bool NeedsAttention() => (shown.PackLaunchProjected ? shown.Issues.Count > 0 || shown.Notices.Count > 0 : shown.HasErrors) ||
                shown.PlatformReviewNotes().Count > 0;
            bool NeedsPlan() => !shown.PackLaunchProjected || NeedsAttention();
            ModDependencyAutoFill.Plan EmptyPlan() => new() { Root = Folder, Report = Report };
            ModDependencyAutoFill.Plan AutoFill(CancellationToken cancellation)
            {
                if (!NeedsPlan()) return EmptyPlan();
                var plan = ModDependencyAutoFill.BuildPlan(Folder, Report, cancellation);
                return ModDependencyInspector.CanOfferLaunchRepair(Report, shown, plan) ? plan : EmptyPlan();
            }
            return new global::PCLCS.LegacyLaunchDependencyReport()
            {
                Source = shown,
                ReadHasErrors = () => shown.HasErrors,
                ReadNeedsAttention = NeedsAttention,
                WasAccepted = new Func<global::System.Boolean>(() => global::PCL.LaunchDependencyCheck.WasAccepted(Folder, Report)),
                Accept = new Action(() => global::PCL.LaunchDependencyCheck.Accept(Folder, Report)),
                BuildAutoFill = Token => DependencyPlan(AutoFill(Token)),
                BuildActivation = Token => DependencyPlan(NeedsPlan() ? ModDependencyActivation.Prepare(Folder, Report, Token) : EmptyPlan())
            };
        }
        private static global::PCLCS.LegacyLaunchDependencyPlan DependencyPlan(global::PCL.ModDependencyAutoFill.Plan Plan)
        {
            return new global::PCLCS.LegacyLaunchDependencyPlan()
            {
                Source = Plan,
                ReadRoot = new Func<global::System.String>(() => Plan.Root),
                ReadActionText = new Func<global::System.String>(() => Plan.ActionText),
                WriteCaption = new Action<global::System.String>(Value => Plan.Caption = Value),
                ReadItemsCount = new Func<global::System.Int32>(() => Plan.Items.Count),
                ReadEnablesCount = new Func<global::System.Int32>(() => Plan.Enables.Count),
                ConfirmAuthorReplacement = () => Plan.AuthorReplacementConfirmed = true,
                Install = new Func<global::System.Threading.CancellationToken, global::System.Int32>(Token => global::PCL.ModDependencyAutoFill.Install(Plan, Token))
            };
        }
        private static global::System.Int32 ConfirmDependencies(global::PCLCS.LegacyLaunchDependencyReport Report, global::PCLCS.LegacyLaunchDependencyPlan Plan, global::System.Boolean AfterRepair)
        {
            global::PCL.ModDependencyInspector.InspectionReport Original = (global::PCL.ModDependencyInspector.InspectionReport)Report.Source;
            if (AfterRepair)
                return global::PCL.ModMain.MyMsgBoxConfirmContent("前置已处理，仍有模组问题需要核对。", "启动前模组检查", "返回 Mod 管理", () => new global::PCL.ModDependencyCheckView(Original), "取消启动", "仍然启动", WarningButton: 3);
            global::PCL.ModDependencyAutoFill.Plan OriginalPlan = (global::PCL.ModDependencyAutoFill.Plan)Plan.Source;
            return global::PCL.ModMain.MyMsgBoxConfirmContent("请检查以下模组问题。", "启动前模组检查", OriginalPlan.ActionText, () => new global::PCL.ModDependencyCheckView(Original, OriginalPlan), "取消启动", "仍然启动", WarningButton: 3);
        }
        private static void OpenDependencyMods(global::PCL.ModMinecraft.McInstance Instance)
        {
            global::PCL.PageInstanceLeft.Instance = Instance;
            global::PCL.ModMain.FrmMain.PageChange((global::PCL.FormMain.PageStackData)global::PCL.FormMain.PageType.InstanceSetup, global::PCL.FormMain.PageSubType.InstanceMod);
        }

        public static global::System.Boolean McLaunchStart(global::PCL.ModLaunch.McLaunchOptions Options = null)
        {
            return LauncherApplicationServices.Launch.Start(Options);
        }
        internal static bool StartFromApplication(McLaunchOptions options) => Service.McLaunchStart(options);
        internal static PCLCS.MinecraftLaunchLog CurrentLaunchLog => Service.CurrentLaunchLog;
        public static void McLaunchLog(global::System.String Text, global::MeloongCore.LogLevel Level = global::MeloongCore.LogLevel.Info)
        {
            global::PCL.ModLaunch.Service.McLaunchLog(Text, Level);
        }
        private static void McLaunchState(global::PCL.ModLoader.LoaderTask<global::PCL.ModLaunch.McLaunchOptions, global::System.Object> Loader)
        {
            global::PCL.ModLaunch.Service.McLaunchState(TaskPort(Loader));
        }
        private static void McLaunchStart(global::PCL.ModLoader.LoaderTask<global::PCL.ModLaunch.McLaunchOptions, global::System.Object> Loader)
        {
            global::PCL.ModLaunch.Service.McLaunchStart(TaskPort(Loader));
        }
        private static void McLaunchDependencyCheck(global::PCL.ModLoader.LoaderTask<global::System.Int32, global::System.Int32> Loader)
        {
            global::PCL.ModLaunch.Service.McLaunchDependencyCheck(TaskPort(Loader));
        }
        private static void InstallLaunchDependencies(global::PCL.ModMinecraft.McInstance Instance, global::PCL.ModDependencyAutoFill.Plan Plan, global::System.Threading.CancellationToken Token)
        {
            global::PCL.ModLaunch.Service.InstallLaunchDependencies(Instance, global::PCL.ModLaunch.DependencyPlan(Plan), Token);
        }
        private static void McLaunchMemoryOptimize(global::PCL.ModLoader.LoaderTask<global::System.Int32, global::System.Int32> Loader)
        {
            global::PCL.ModLaunch.Service.McLaunchMemoryOptimize(TaskPort(Loader));
        }
        private static void McLaunchPrecheck()
        {
            global::PCL.ModLaunch.Service.McLaunchPrecheck();
        }
        public static global::System.String McLoginName()
        {
            if (GlassSkinSites.CurrentForLaunch() is { } character) return character.Profile.Name;
            return global::PCL.ModLaunch.Service.McLoginName();
        }
        public static global::System.String McLoginAble()
        {
            return global::PCL.ModLaunch.Service.McLoginAble();
        }
        public static global::System.String McLoginAble(global::PCL.ModLaunch.McLoginData LoginData)
        {
            return global::PCL.ModLaunch.Service.McLoginAble(LoginData);
        }
        public static global::PCL.ModLaunch.McLoginData McLoginInput()
        {
            return global::PCL.ModLaunch.Service.McLoginInput();
        }
        private static void McLoginStart(global::PCL.ModLoader.LoaderTask<global::PCL.ModLaunch.McLoginData, global::PCL.ModLaunch.McLoginResult> Data)
        {
            global::PCL.ModLaunch.Service.McLoginStart(LoginPort(Data));
        }
        private static void McLoginMsStart(global::PCL.ModLoader.LoaderTask<global::PCL.ModLaunch.McLoginMs, global::PCL.ModLaunch.McLoginResult> Data)
        {
            global::PCL.ModLaunch.Service.McLoginMsStart(LoginPort(Data));
        }
        private static void McLoginServerStart(global::PCL.ModLoader.LoaderTask<global::PCL.ModLaunch.McLoginServer, global::PCL.ModLaunch.McLoginResult> Data)
        {
            var task = LoginPort(Data);
            if (Data.Input.SkinSite is { } character) {
                task.Progress = .1;
                // Authentication resumes on a pool thread; cancellation belongs to this loader run.
                Data.Output = GlassSkinSites.LoginForLaunch(character, Data.CaptureCancellationCheck()).GetAwaiter().GetResult();
                task.Progress = .95;
                return;
            }
            throw new ArgumentException("请在账号页选择外置登录角色。");
        }
        private static void McLoginLegacyStart(global::PCL.ModLoader.LoaderTask<global::PCL.ModLaunch.McLoginLegacy, global::PCL.ModLaunch.McLoginResult> Data)
        {
            global::PCL.ModLaunch.Service.McLoginLegacyStart(LoginPort(Data));
        }
        private static (global::System.String OAuthAccessToken, global::System.String OAuthRefreshToken) MsLoginStep1New(global::PCL.ModLoader.LoaderTask<global::PCL.ModLaunch.McLoginMs, global::PCL.ModLaunch.McLoginResult> Data)
        {
            return global::PCL.ModLaunch.Service.MsLoginStep1New(LoginPort(Data));
        }
        private static (global::System.String OAuthAccessToken, global::System.String OAuthRefreshToken) MsLoginStep1Refresh(global::System.String Code)
        {
            return global::PCL.ModLaunch.Service.MsLoginStep1Refresh(Code);
        }
        private static global::System.String MsLoginStep2(global::System.String AccessToken)
        {
            return global::PCL.ModLaunch.Service.MsLoginStep2(AccessToken);
        }
        private static (global::System.String XSTSToken, global::System.String UHS) MsLoginStep3(global::System.String XBLToken)
        {
            return global::PCL.ModLaunch.Service.MsLoginStep3(XBLToken);
        }
        private static (global::System.String AccessToken, global::System.Int32 ExpiresAt) MsLoginStep4((global::System.String XSTSToken, global::System.String UHS) Tokens)
        {
            return global::PCL.ModLaunch.Service.MsLoginStep4(Tokens);
        }
        private static void MsLoginStep5(global::System.String AccessToken)
        {
            global::PCL.ModLaunch.Service.MsLoginStep5(AccessToken);
        }
        private static (global::System.String UUID, global::System.String UserName, global::System.String ProfileJson) MsLoginStep6(global::System.String AccessToken)
        {
            return global::PCL.ModLaunch.Service.MsLoginStep6(AccessToken);
        }
        public static global::System.Object McLoginLegacyUuid(global::System.String Name)
        {
            return global::PCL.ModLaunch.Service.McLoginLegacyUuid(Name);
        }
        private static void McLaunchJava(global::PCL.ModLoader.LoaderTask<global::System.Int32, global::System.Int32> Task)
        {
            global::PCL.ModLaunch.Service.McLaunchJava(TaskPort(Task));
        }
        private static void McLaunchArgumentMain(global::PCL.ModLoader.LoaderTask<global::System.String, global::System.Int32> Loader)
        {
            global::PCL.ModLaunch.Service.McLaunchArgumentMain(TaskPort(Loader));
        }
        private static global::System.Collections.Generic.List<global::System.String> McLaunchArgumentsJVM()
        {
            return global::PCL.ModLaunch.Service.McLaunchArgumentsJVM();
        }
        private static global::System.Collections.Generic.List<global::System.String> McLaunchArgumentsGame()
        {
            return global::PCL.ModLaunch.Service.McLaunchArgumentsGame();
        }
        private static global::System.Collections.Generic.IEnumerable<(global::System.String Key, global::System.String Value)> McLaunchArgumentsReplace(global::System.Collections.Generic.List<global::System.String> Arguments)
        {
            return global::PCL.ModLaunch.Service.McLaunchArgumentsReplace(Arguments);
        }
        private static global::System.Collections.Generic.IEnumerable<global::System.String> SplitJavaArguments(global::System.String Arg)
        {
            return global::PCL.ModLaunch.Service.SplitJavaArguments(Arg);
        }
        private static global::System.Collections.Generic.List<global::System.String> DeduplicateJavaArguments(global::System.Collections.Generic.List<global::System.String> Args, global::System.Boolean IsJVMArgs)
        {
            return global::PCL.ModLaunch.Service.DeduplicateJavaArguments(Args, IsJVMArgs);
        }
        private static void McLaunchNatives(global::PCL.ModLoader.LoaderTask<global::System.Int32, global::System.Int32> Loader)
        {
            global::PCL.ModLaunch.Service.McLaunchNatives(TaskPort(Loader));
        }
        public static global::System.String GetNativesFolder(global::PCL.ModMinecraft.McInstance Instance = null)
        {
            return global::PCL.ModLaunch.Service.GetNativesFolder(Instance);
        }
        private static void McLaunchPrerun()
        {
            global::PCL.ModLaunch.Service.McLaunchPrerun();
        }
        private static void McLaunchCustom(global::PCL.ModLoader.LoaderTask<global::System.Int32, global::System.Int32> Loader)
        {
            global::PCL.ModLaunch.Service.McLaunchCustom(TaskPort(Loader));
        }
        private static void McLaunchRun(global::PCL.ModLoader.LoaderTask<global::System.Int32, global::System.Diagnostics.Process> Loader)
        {
            global::PCL.ModLaunch.Service.McLaunchRun(TaskPort(Loader));
        }
        private static void McLaunchWait(global::PCL.ModLoader.LoaderTask<global::System.Diagnostics.Process, global::System.Int32> Loader)
        {
            global::PCL.ModLaunch.Service.McLaunchWait(TaskPort(Loader));
        }
        private static void McLaunchEnd()
        {
            global::PCL.ModLaunch.Service.McLaunchEnd();
        }

    }
}
