using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;

namespace PclLfNativeInteraction;

// Exact reviewed informational dialogs only; no regex or unknown-dialog fallback.
internal static class ReviewedInformationNotice
{
    private const string PreviousHighlights = "- PCLLF 原创独立代码采用 MPL-2.0，关于页可离线查看许可与来源\r\n- 个人基础设置同步独立侧栏，全局和版本设置均支持编辑后保存\r\n- 修复跨平台前置误报和模组更新漏报，保留本地依赖版本范围检查\r\n- 首页更多设置可统一收起面板，展开沿用 PCL 回弹动画\r\n- 修复深色主题提示框，完善原生开关、键位和拖动条对照\r\n- 预发布精简版适用于 Windows x64，运行前需 .NET 10 Desktop Runtime";
    private const string CurrentHighlights = "- 下载模组时按真实身份替换同模组版本，新增重复筛选与简介翻译\r\n- 完善替代前置、NeoForge 与 Quilt 依赖匹配，清楚标注禁止共存版本\r\n- 优化依赖影响检查与增量索引，修复删除副本时连带删除同名文件的问题\r\n- 修复主页账号遮挡，启动时统一收起更多设置面板，结束或取消后恢复\r\n- 完善资源搜索项目身份核对与旧版启动器升级兼容\r\n- 正式精简版适用于 Windows x64，运行前需 .NET 10 Desktop Runtime";
    private const string Version150Highlights = "- 支持 MultiMC／Prism 实例导入、组件管理与整合包维护\r\n- 下载 Mod 前确认必需前置，卡片展示图标、版本与安装状态\r\n- 启动前可启用精确匹配且兼容的已禁用前置，减少重复核对提示\r\n- 存档备份与环境还原点支持全局默认、实例独立配置和全部保留\r\n- 加快本地版本列表扫描，优化备份与还原点设置界面\r\n- Windows x64 正式版不内带运行时，需 .NET 10 Desktop Runtime";
    private const string Version151Highlights = "- 整合包更新支持配置键值合并，同一键冲突可在预览选择\r\n- 批量更新模组前核对必需前置，完善 NeoForge 内嵌库识别\r\n- 修复拖拽安装模组时的线程错误\r\n- 保护受影响 Forge／NeoForge 实例的自定义键位和组合键\r\n- 修复 GTNH 等整合包接力启动时的崩溃误报\r\n- Windows x64 版需 .NET 10 Desktop Runtime";
    private const string FirstWpfPreviewHighlights = "- 新的 WPF 工作台覆盖首页、账号、资源中心和实例设置\r\n- 支持动态壁纸、磨砂材质、深浅色切换和页面过渡\r\n- 预发布版适用于 Windows x64，运行前需 .NET 10 Desktop Runtime";
    private const string SecondWpfPreviewHighlights = "- 修复资源中心和收藏的中文输入，搜索先展示已返回的结果\r\n- 改善动态壁纸、页面过渡和崩溃提示的流畅度\r\n- 更新背景音乐设置、播放器和音频可视化\r\n- Windows x64 预发布版需 .NET 10 Desktop Runtime";
    private const string ThirdWpfPreviewHighlights = "- 新增可选陶瓦联机，支持创建房间和通过房间码加入\r\n- 修复部分外置登录启动被取消的问题，改善游戏进程识别\r\n- 优化实例资源列表滚动和页面切换，修正联机按钮字色\r\n- Windows x64 预发布版需 .NET 10 Desktop Runtime";
    private const string Preview4Highlights = "- 新增 Java 管理和下载页，支持更多发行版及 32 位 Java\r\n- 修复首次启动的中文与个人设置，让游戏内修改保留在当前实例\r\n- 优化资源分页、动态壁纸、启动等待和滑轨拖动，压缩更新下载包\r\n- Windows x64 预发布版需 .NET 10 Desktop Runtime";
    private const string Version160Highlights = "- 新版 WPF 工作台正式上线，支持深浅外观、动态壁纸与背景音乐\r\n- 改进资源排序和收藏备注，新增带贴图的 3D 投影预览\r\n- 完善 Java 管理、可选陶瓦联机和自定义主页兼容\r\n- Windows x64 正式版需 .NET 10 Desktop Runtime";
    private const string Version161Highlights = "- 经典界面与现代工作台可即时切换，首次从经典界面切换时可跟随界面导览\r\n- 优化工作台磨砂、壁纸性能与侧栏配色\r\n- 改进资源搜索与筛选，保护整合包原有依赖和模组键位\r\n- Windows x64 正式版需 .NET 10 Desktop Runtime";
    private const string Version162Highlights = "- 新旧界面新增设置分类，现代工作台的实例资源列表更紧凑\r\n- 降低下载内存开销，修复部分 MMC 整合包的 Java 启动问题\r\n- 修复新闻主页手动刷新时的跨线程错误\r\n- Windows x64 正式版需 .NET 10 Desktop Runtime";
    private const string Version170Highlights = "- 新旧界面新增独立游戏日志窗口，可筛选、复制日志并查看游戏资源占用\r\n- 收藏支持多选和批量下载，安装前检查与现有模组的兼容性\r\n- 改善大型投影预览、实例启动和新旧界面间的数据同步\r\n- Windows x64 正式版需 .NET 10 Desktop Runtime";
    private const string LatestHighlights = "- Mod、地图、数据包、资源包和光影包支持一键安装到所选实例，也可单独另存为\r\n- 收藏批量下载优先显示当前实例，修复部分 Mod 兼容性预检误报\r\n- 游戏日志支持导出运行栈，音乐播放器新增单曲循环\r\n- 改进账号切换和投影预览，修复部分实例无法更新 Mod 的问题\r\n- Windows x64 正式版需 .NET 10 Desktop Runtime";
    internal const string SuppressionLabel = "下次更新前不再弹出";

    internal static ReviewedNotice ForTitle(string title, string style = "plain", string source = "local")
    {
        if (style == "plain" && source == "local") return new(title, style, source, CaptionForTitle(title), "");
        string version = title switch
        {
            "PCL Living Fork dev_edition 更新说明" => "dev_edition",
            "PCL Living Fork 1.4.2-pre-1 更新说明" => "1.4.2-pre-1",
            "PCL Living Fork 1.4.0 更新说明" => "1.4.0",
            "PCL Living Fork 1.4.1 更新说明" => "1.4.1",
            "PCL Living Fork 1.4.3 更新说明" => "1.4.3",
            "PCL Living Fork 1.5.0 更新说明" => "1.5.0",
            "PCL Living Fork 1.5.1 更新说明" => "1.5.1",
            "PCL Living Fork 1.6.0-pre-1 更新说明" => "1.6.0-pre-1",
            "PCL Living Fork 1.6.0-pre-2 更新说明" => "1.6.0-pre-2",
            "PCL Living Fork 1.6.0-pre-3 更新说明" => "1.6.0-pre-3",
            "PCL Living Fork 1.6.0-pre-4 更新说明" => "1.6.0-pre-4",
            "PCL Living Fork 1.6.0 更新说明" => "1.6.0",
            "PCL Living Fork 1.6.1 更新说明" => "1.6.1",
            "PCL Living Fork 1.6.2 更新说明" => "1.6.2",
            "PCL Living Fork 1.7.0 更新说明" => "1.7.0",
            "PCL Living Fork 1.7.1 更新说明" => "1.7.1",
            _ => throw new InvalidOperationException("PENDING: only exact reviewed Markdown notice titles may be dismissed.")
        };
        if (style is not ("markdown-suppress" or "markdown") || source is not ("local" or "published-or-local") ||
            (source == "published-or-local" && version is not ("1.4.0" or "1.4.1" or "1.4.3" or "1.5.0" or "1.5.1" or "1.6.0" or "1.6.1" or "1.6.2" or "1.7.0" or "1.7.1")) ||
            (style == "markdown" && (version is not ("1.4.0" or "1.4.1" or "1.4.3" or "1.5.0" or "1.5.1" or "1.6.0" or "1.6.1" or "1.6.2" or "1.7.0" or "1.7.1") || source != "published-or-local")))
            throw new InvalidOperationException("PENDING: reviewed Markdown notice metadata binding differs.");
        string caption = "基于 PCL 官方开源版的第三方版本。\r\n" + (style == "markdown" ? "暂未读取到当前版本的完整发布说明，以下为本地简述。" : "以下为当前版本的本地简述。");
        string plain = CaptionForTitle("PCL Living Fork " + version + " 版本说明");
        return new(title, style, source, caption, plain[(plain.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4)..]);
    }

    internal static string NormalizeDocument(string text)
    {
        // UIA may omit list markers or return a bullet and extra paragraph
        // whitespace. Keep every word, punctuation mark and its order intact.
        string withoutMarkers = Regex.Replace(text, @"(?m)^[\t ]*[-*+\u2022\u25cf\u25aa][\t ]*", "");
        return Regex.Replace(withoutMarkers, @"\s+", " ").Trim();
    }

    internal static bool IsConfirmButtonId(string id) =>
        id.StartsWith("Btn1", StringComparison.Ordinal) && id.AsSpan(4).IndexOfAnyExceptInRange('0', '9') == -1;

    internal static void VerifyRichGeometry(Rect client, Rect title, Rect content, Rect document, Rect? suppression, Rect confirm, Rect published)
    {
        var all = new List<Rect> { title, content, document, confirm, published };
        if (suppression is Rect check) all.Add(check);
        if (all.Any(rect => rect.IsEmpty || rect.Width <= 0 || rect.Height <= 0 || !client.Contains(rect)) ||
            title.Bottom > content.Top || !content.Contains(document) || content.Bottom > confirm.Top || content.Bottom > published.Top ||
            confirm.IntersectsWith(published) || (suppression is Rect footer && (!content.Contains(footer) || document.Bottom > footer.Top || footer.IntersectsWith(confirm) || footer.IntersectsWith(published))))
            throw new InvalidOperationException("PENDING: reviewed Markdown notice/document/footer/button geometry differs or is clipped.");
    }

    internal static string CaptionForTitle(string title)
    {
        string version = title switch
        {
            "PCL Living Fork 1.3.5-pre-3 版本说明" => "1.3.5-pre-3",
            "PCL Living Fork 1.4.0-pre-4 版本说明" => "1.4.0-pre-4",
            "PCL Living Fork 1.4.0 版本说明" => "1.4.0",
            "PCL Living Fork 1.4.1 版本说明" => "1.4.1",
            "PCL Living Fork 1.4.3 版本说明" => "1.4.3",
            "PCL Living Fork 1.5.0 版本说明" => "1.5.0",
            "PCL Living Fork 1.5.1 版本说明" => "1.5.1",
            "PCL Living Fork 1.6.0-pre-1 版本说明" => "1.6.0-pre-1",
            "PCL Living Fork 1.6.0-pre-2 版本说明" => "1.6.0-pre-2",
            "PCL Living Fork 1.6.0-pre-3 版本说明" => "1.6.0-pre-3",
            "PCL Living Fork 1.6.0-pre-4 版本说明" => "1.6.0-pre-4",
            "PCL Living Fork 1.6.0 版本说明" => "1.6.0",
            "PCL Living Fork 1.6.1 版本说明" => "1.6.1",
            "PCL Living Fork 1.6.2 版本说明" => "1.6.2",
            "PCL Living Fork 1.7.0 版本说明" => "1.7.0",
            "PCL Living Fork 1.7.1 版本说明" => "1.7.1",
            "PCL Living Fork dev_edition 版本说明" => "dev_edition",
            "PCL Living Fork 1.4.2-pre-1 版本说明" => "1.4.2-pre-1",
            _ => throw new InvalidOperationException("PENDING: only exact reviewed information notices may be dismissed.")
        };
        string highlights = version == "1.3.5-pre-3"
            ? "- 首页可开关模组依赖检查与自动补全\r\n- 整合包更新按分类预览，下载显示实际进度\r\n- 还原点可选设置自动清理上限，手动记录单独保留"
            : (version == "1.4.0-pre-4" ? "- 主产品迁移至 C#/.NET 10，精简版需 .NET 10 Desktop Runtime\r\n- 更新页新增版本搜索、当前版本标记与 Markdown 说明\r\n- 修复图片、中文搜索、资源详情异常及删除版本卡顿" : (version is "1.4.1" or "dev_edition" ? "- 全局项目收藏：下载、版本资源管理与收藏页同步，跨文件和版本去重\r\n- 整合包更新独立侧栏，预览中处理缺失前置与不兼容模组\r\n- 更新任务分项显示原生进度，增加文件读取和写入速度\r\n- 顶栏快捷切换深浅色，圆角侧栏、渐变光圈与夜间星光\r\n- 更新公告可选择下次更新前不再弹出，暂缓更新后可从顶栏重开\r\n- 改善部分 Windows 10 启动兼容性，更新 README 与项目日历\r\n- 精简版适用于 Windows x64，运行前需 .NET 10 Desktop Runtime" : "- 汇总四个预发布版本，包含依赖、主题、登录隔离与本次实机修复\r\n- C#/.NET 10 与 Windows x64；运行前需 .NET 10 Desktop Runtime\r\n- 完善依赖索引、内嵌前置识别与补全、深浅色主题和面板不透明度\r\n- 原生更新页支持版本搜索、通道选择与 Markdown 更新说明\r\n- 备份、克隆、恢复显示实际进度；存档与资源支持正倒序\r\n- 微软登录缓存使用 _LF 隔离；修复图标、中文搜索与删除卡顿\r\n- 整包更新保护个人修改和世界数据，修复配置误关联与冲突预览"));
        if (version == "1.4.3") highlights = CurrentHighlights;
        if (version == "1.5.0") highlights = Version150Highlights;
        if (version == "1.5.1") highlights = Version151Highlights;
        if (version == "1.6.0-pre-1") highlights = FirstWpfPreviewHighlights;
        if (version == "1.6.0-pre-2") highlights = SecondWpfPreviewHighlights;
        if (version == "1.6.0-pre-3") highlights = ThirdWpfPreviewHighlights;
        if (version == "1.6.0-pre-4") highlights = Preview4Highlights;
        if (version == "1.6.0") highlights = Version160Highlights;
        if (version is "dev_edition" or "1.7.1") highlights = LatestHighlights;
        if (version == "1.7.0") highlights = Version170Highlights;
        if (version == "1.6.2") highlights = Version162Highlights;
        if (version == "1.6.1") highlights = Version161Highlights;
        if (version == "1.4.2-pre-1") highlights = PreviousHighlights;
        return "PCL Living Fork " + version + " 是基于 PCL 官方开源版的第三方版本。\r\n\r\n" + highlights;
    }

    internal static void VerifyPolicy()
    {
        if (!IsConfirmButtonId("Btn1") || !IsConfirmButtonId("Btn191") || IsConfirmButtonId("Btn292") || IsConfirmButtonId("Btn1Other"))
            throw new InvalidOperationException("Reviewed confirm button ID handling differs.");
        foreach (string version in new[] { "1.3.5-pre-3", "1.4.0-pre-4", "1.4.0", "1.4.1", "1.4.2-pre-1", "1.4.3", "1.5.0", "1.5.1", "1.6.0-pre-1", "1.6.0-pre-2", "1.6.0-pre-3", "1.6.0-pre-4", "1.6.0", "1.6.1", "1.6.2", "1.7.0", "1.7.1", "dev_edition" })
        {
            string caption = CaptionForTitle("PCL Living Fork " + version + " 版本说明");
            string expected = "PCL Living Fork " + version + " 是基于 PCL 官方开源版的第三方版本。\r\n\r\n" +
                (version == "1.3.5-pre-3"
                    ? "- 首页可开关模组依赖检查与自动补全\r\n- 整合包更新按分类预览，下载显示实际进度\r\n- 还原点可选设置自动清理上限，手动记录单独保留"
                    : (version == "1.4.0-pre-4" ? "- 主产品迁移至 C#/.NET 10，精简版需 .NET 10 Desktop Runtime\r\n- 更新页新增版本搜索、当前版本标记与 Markdown 说明\r\n- 修复图片、中文搜索、资源详情异常及删除版本卡顿" : (version is "1.4.1" or "dev_edition" ? "- 全局项目收藏：下载、版本资源管理与收藏页同步，跨文件和版本去重\r\n- 整合包更新独立侧栏，预览中处理缺失前置与不兼容模组\r\n- 更新任务分项显示原生进度，增加文件读取和写入速度\r\n- 顶栏快捷切换深浅色，圆角侧栏、渐变光圈与夜间星光\r\n- 更新公告可选择下次更新前不再弹出，暂缓更新后可从顶栏重开\r\n- 改善部分 Windows 10 启动兼容性，更新 README 与项目日历\r\n- 精简版适用于 Windows x64，运行前需 .NET 10 Desktop Runtime" : "- 汇总四个预发布版本，包含依赖、主题、登录隔离与本次实机修复\r\n- C#/.NET 10 与 Windows x64；运行前需 .NET 10 Desktop Runtime\r\n- 完善依赖索引、内嵌前置识别与补全、深浅色主题和面板不透明度\r\n- 原生更新页支持版本搜索、通道选择与 Markdown 更新说明\r\n- 备份、克隆、恢复显示实际进度；存档与资源支持正倒序\r\n- 微软登录缓存使用 _LF 隔离；修复图标、中文搜索与删除卡顿\r\n- 整包更新保护个人修改和世界数据，修复配置误关联与冲突预览")));
            if (version == "1.4.3") expected = "PCL Living Fork " + version + " 是基于 PCL 官方开源版的第三方版本。\r\n\r\n" + CurrentHighlights;
            if (version == "1.5.0") expected = "PCL Living Fork " + version + " 是基于 PCL 官方开源版的第三方版本。\r\n\r\n" + Version150Highlights;
            if (version == "1.5.1") expected = "PCL Living Fork " + version + " 是基于 PCL 官方开源版的第三方版本。\r\n\r\n" + Version151Highlights;
            if (version == "1.6.0-pre-1") expected = "PCL Living Fork " + version + " 是基于 PCL 官方开源版的第三方版本。\r\n\r\n" + FirstWpfPreviewHighlights;
            if (version == "1.6.0-pre-2") expected = "PCL Living Fork " + version + " 是基于 PCL 官方开源版的第三方版本。\r\n\r\n" + SecondWpfPreviewHighlights;
            if (version == "1.6.0-pre-3") expected = "PCL Living Fork " + version + " 是基于 PCL 官方开源版的第三方版本。\r\n\r\n" + ThirdWpfPreviewHighlights;
            if (version == "1.6.0-pre-4") expected = "PCL Living Fork " + version + " 是基于 PCL 官方开源版的第三方版本。\r\n\r\n" + Preview4Highlights;
            if (version == "1.6.0") expected = "PCL Living Fork " + version + " 是基于 PCL 官方开源版的第三方版本。\r\n\r\n" + Version160Highlights;
            if (version is "dev_edition" or "1.7.1") expected = "PCL Living Fork " + version + " 是基于 PCL 官方开源版的第三方版本。\r\n\r\n" + LatestHighlights;
            if (version == "1.7.0") expected = "PCL Living Fork " + version + " 是基于 PCL 官方开源版的第三方版本。\r\n\r\n" + Version170Highlights;
            if (version == "1.6.2") expected = "PCL Living Fork " + version + " 是基于 PCL 官方开源版的第三方版本。\r\n\r\n" + Version162Highlights;
            if (version == "1.6.1") expected = "PCL Living Fork " + version + " 是基于 PCL 官方开源版的第三方版本。\r\n\r\n" + Version161Highlights;
            if (version == "1.4.2-pre-1") expected = "PCL Living Fork " + version + " 是基于 PCL 官方开源版的第三方版本。\r\n\r\n" + PreviousHighlights;
            if (!string.Equals(caption, expected, StringComparison.Ordinal))
                throw new InvalidOperationException("Reviewed information notice body changed.");
        }
        foreach (string title in new[] { "PCL Living Fork 更新失败", "PCL Living Fork 1.4.0-pre-5 版本说明", "PCL Living Fork dev_edition 版本说明 suffix", "PCL Living Fork dev_edition\n版本说明", "" })
        {
            bool refused = false;
            try { _ = CaptionForTitle(title); }
            catch (InvalidOperationException) { refused = true; }
            if (!refused) throw new InvalidOperationException("Unknown information notice was accepted.");
        }
        void Refuse(Action action)
        {
            bool refused = false; try { action(); } catch (InvalidOperationException) { refused = true; }
            if (!refused) throw new InvalidOperationException("Unsafe rich information notice was accepted.");
        }
        foreach (string version in new[] { "dev_edition", "1.4.0", "1.4.1", "1.4.2-pre-1", "1.4.3", "1.5.0", "1.5.1", "1.6.0-pre-1", "1.6.0-pre-2", "1.6.0-pre-3", "1.6.0-pre-4", "1.6.0", "1.6.1", "1.6.2", "1.7.0", "1.7.1" })
        {
            string title = "PCL Living Fork " + version + " 更新说明", source = version is "dev_edition" or "1.4.2-pre-1" or "1.6.0-pre-1" or "1.6.0-pre-2" or "1.6.0-pre-3" or "1.6.0-pre-4" ? "local" : "published-or-local";
            var notice = ForTitle(title, "markdown-suppress", source);
            string log = "00:00:00.001 I [MessageDialogController] 普通弹窗：" + title + "\r\n" + string.Join("\r\n", notice.LogCaption.Split("\r\n").Select(line => "00:00:00.001 I [MessageDialogController] " + line)) + "\r\n";
            notice.VerifyLogCaption(log);
            notice.VerifyLogCaption(log.Replace("[MessageDialogController]", "[GlassMessageDialog]", StringComparison.Ordinal));
            notice.VerifyDocument(notice.DocumentText);
            notice.VerifyDocument(notice.DocumentText.Replace("- ", "• ").Replace("\r\n", "\r\n\r\n"));
            notice.VerifyDocument(notice.DocumentText.Replace("- ", ""));
            Refuse(() => notice.VerifyDocument(notice.DocumentText + "\r\n额外内容"));
            string changed = notice.DocumentText.Insert(2, "篡改");
            Refuse(() => notice.VerifyDocument(changed));
            Refuse(() => notice.VerifyDocument(notice.DocumentText[..40]));
            Refuse(() => notice.VerifyLogCaption(log.Replace("本地简述", "完整发布说明")));
            Refuse(() => notice.VerifyLogCaption(log.TrimEnd('\r', '\n')));
            Refuse(() => notice.VerifyLogCaption(log + "00:00:00.002 I [MessageDialogController] extra\r\n"));
            Refuse(() => notice.VerifyLogCaption(log + log));
            Refuse(() => notice.VerifyLogCaption(log.Replace("普通弹窗：", "选择弹窗：")));
            Refuse(() => notice.VerifyLogCaption(log + "00:00:00.002 I [MessageDialogController] 普通弹窗：\r\n"));
            Refuse(() => notice.VerifyLogCaption(log + "00:00:00.002 I [MessageDialogController] 普通弹窗：删除所有版本？\r\n"));
            Refuse(() => ForTitle(title, "plain", source));
        }
        Refuse(() => ForTitle("PCL Living Fork 1.4.2 更新说明", "markdown-suppress", "local"));
        Refuse(() => ForTitle("PCL Living Fork dev_edition 更新说明", "markdown-suppress", "local").VerifyDocument(PreviousHighlights));
        Refuse(() => ForTitle("PCL Living Fork 1.4.2-pre-1 更新说明", "markdown-suppress", "local").VerifyDocument(CurrentHighlights));
        Refuse(() => ForTitle("PCL Living Fork dev_edition 更新说明", "markdown-suppress", "published-or-local"));
        Refuse(() => ForTitle("PCL Living Fork dev_edition 更新说明 suffix", "markdown-suppress", "local"));
        var earlier = ForTitle("PCL Living Fork 1.4.0 更新说明", "markdown", "published-or-local");
        earlier.VerifyDocument(earlier.DocumentText);
        earlier.VerifyLogCaption("00:00:00.001 I [MessageDialogController] 普通弹窗：PCL Living Fork 1.4.0 更新说明\r\n00:00:00.001 I [MessageDialogController] 基于 PCL 官方开源版的第三方版本。\r\n00:00:00.001 I [MessageDialogController] 暂未读取到当前版本的完整发布说明，以下为本地简述。\r\n");
        Refuse(() => ForTitle("PCL Living Fork 1.4.0 更新说明", "markdown", "local"));
        var client = new Rect(0, 0, 1000, 800); var titleRect = new Rect(100, 50, 400, 30);
        var content = new Rect(100, 100, 700, 450); var document = new Rect(100, 100, 700, 390); var checkRect = new Rect(100, 510, 240, 20);
        var confirm = new Rect(550, 580, 60, 20); var published = new Rect(650, 580, 100, 20);
        VerifyRichGeometry(client, titleRect, content, document, checkRect, confirm, published);
        Refuse(() => VerifyRichGeometry(client, titleRect, content, document, new Rect(100, 480, 240, 20), confirm, published));
        Refuse(() => VerifyRichGeometry(client, titleRect, content, document, checkRect, new Rect(550, 540, 60, 20), published));
        Refuse(() => VerifyRichGeometry(client, titleRect, content, document, checkRect, confirm, confirm));
        Refuse(() => VerifyRichGeometry(new Rect(0, 0, 600, 800), titleRect, content, document, checkRect, confirm, published));
        Console.WriteLine("PASS exact reviewed plain/Markdown notice policy: complete local body, metadata/log caption, marker/whitespace variants and footer geometry; unknown, changed, clipped, duplicate and online notices refused. No UI, product, profile or input action.");
    }
}

internal sealed record ReviewedNotice(string Title, string Style, string Source, string LogCaption, string DocumentText)
{
    internal bool IsMarkdown => Style != "plain";
    internal bool HasSuppression => Style == "markdown-suppress";

    internal void VerifyDocument(string text)
    {
        if (!IsMarkdown || text.Length > 16000 || ReviewedInformationNotice.NormalizeDocument(text) != ReviewedInformationNotice.NormalizeDocument(DocumentText))
            throw new InvalidOperationException("PENDING: actual FlowDocument is not the complete reviewed local Markdown body.");
    }

    internal void VerifyLogCaption(string log)
    {
        foreach (Match dialog in Regex.Matches(log, @"(?<Kind>普通|选择|输入)弹窗：(?<Title>[^\r\n]*)"))
            if (dialog.Groups["Kind"].Value != "普通" || dialog.Groups["Title"].Value != Title)
                throw new InvalidOperationException("PENDING: unexpected actual dialog, never auto-clicked: " + dialog.Groups["Title"].Value);
        if (!IsMarkdown) return;
        var body = new List<string>(); bool current = false; int count = 0;
        foreach (Match line in Regex.Matches(log, @"(?m)^\d{2}:\d{2}:\d{2}\.\d{3} I (?:<[^>\r\n]*> )?\[(?:MessageDialogController|GlassMessageDialog)\] (?<Content>[^\r\n]*)\r?\n"))
        {
            string content = line.Groups["Content"].Value;
            if (Regex.IsMatch(content, @"^(?:普通|选择|输入)弹窗："))
            {
                current = content == "普通弹窗：" + Title;
                if (current) count++;
            }
            else if (current && content.Length > 0) body.Add(content);
        }
        if (!log.EndsWith('\n') || count != 1 || string.Join("\r\n", body) != LogCaption)
            throw new InvalidOperationException("PENDING: only the complete reviewed local notice log caption authorizes Markdown dismissal.");
    }
}
