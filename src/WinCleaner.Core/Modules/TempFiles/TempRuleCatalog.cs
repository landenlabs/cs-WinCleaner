namespace WinCleaner.Core.Modules.TempFiles;

/// <summary>
/// The built-in list of temporary-file locations. To support a new app, add a rule here.
/// </summary>
public static class TempRuleCatalog
{
    private const string System = "Windows";
    private const string Browsers = "Browsers";
    private const string Apps = "Applications";
    private const string Dev = "Developer tools";

    /// <summary>Folders that single-file PyInstaller programs unpack to and run from.</summary>
    private static readonly string[] SelfExtracting = ["_MEI*"];

    public static IReadOnlyList<TempRule> CreateDefault()
    {
        var rules = new List<TempRule>
        {
            new FolderRule
            {
                Id = "win.usertemp", Name = "User temporary files", Category = System,
                Description = "Files in your %TEMP% folder that programs left behind. Files newer than the minimum age are kept.",
                Roots = [@"%TEMP%"], DefaultChecked = true, KeepWholeWhenInUse = SelfExtracting,
            },
            new FolderRule
            {
                Id = "win.systemtemp", Name = "Windows temporary files", Category = System,
                Description = "Files in C:\\Windows\\Temp left behind by installers and services.",
                Roots = [@"%SystemRoot%\Temp"], DefaultChecked = true, RequiresAdmin = true, KeepWholeWhenInUse = SelfExtracting,
            },
            new FolderRule
            {
                Id = "win.wer", Name = "Windows error reports", Category = System,
                Description = "Crash and problem reports that were sent to Microsoft or queued.",
                Roots =
                [
                    @"%LocalAppData%\Microsoft\Windows\WER\ReportArchive",
                    @"%LocalAppData%\Microsoft\Windows\WER\ReportQueue",
                    @"%ProgramData%\Microsoft\Windows\WER\ReportArchive",
                    @"%ProgramData%\Microsoft\Windows\WER\ReportQueue",
                    @"%ProgramData%\Microsoft\Windows\WER\Temp",
                ],
                DefaultChecked = true,
            },
            new FolderRule
            {
                Id = "win.crashdumps", Name = "Application crash dumps", Category = System,
                Description = "Memory dumps written when programs crashed. Only needed to debug those crashes.",
                Roots = [@"%LocalAppData%\CrashDumps"], DefaultChecked = true, Risk = RiskLevel.Low,
            },
            new FolderRule
            {
                Id = "win.minidump", Name = "Blue screen minidumps", Category = System,
                Description = "Small memory dumps in C:\\Windows\\Minidump, one per blue screen. Only needed to find the cause of those crashes.",
                Roots = [@"%SystemRoot%\Minidump"], FilePattern = "*.dmp", Recurse = false,
                DefaultChecked = true, RequiresAdmin = true, Risk = RiskLevel.Low,
            },
            new FolderRule
            {
                Id = "win.livekernel", Name = "Live kernel reports", Category = System,
                Description = "Memory dumps in C:\\Windows\\LiveKernelReports from driver and hardware problems that Windows recovered from, "
                    + "such as graphics driver hangs. Can be several GB.",
                // Windows keeps a folder per component here. Not recursing lists only the dumps and leaves those folders alone.
                Roots = [@"%SystemRoot%\LiveKernelReports", @"%SystemRoot%\LiveKernelReports\*"], FilePattern = "*.dmp", Recurse = false,
                RequiresAdmin = true, Risk = RiskLevel.Low,
            },
            new FolderRule
            {
                Id = "win.memorydump", Name = "System memory dump (MEMORY.DMP)", Category = System,
                Description = "The full memory dump from the last blue screen. Can be several GB.",
                Roots = [@"%SystemRoot%"], FilePattern = "MEMORY.DMP", Recurse = false, MinAge = TimeSpan.Zero,
                RequiresAdmin = true, Risk = RiskLevel.Low,
            },
            new FolderRule
            {
                Id = "win.thumbcache", Name = "Thumbnail cache", Category = System,
                Description = "Explorer's picture thumbnails. They are rebuilt when you browse folders. Files in use are skipped.",
                Roots = [@"%LocalAppData%\Microsoft\Windows\Explorer"], FilePattern = "thumbcache_*.db", Recurse = false,
                MinAge = TimeSpan.Zero, Risk = RiskLevel.Low,
            },
            new FolderRule
            {
                Id = "win.inetcache", Name = "Internet cache (WinINet)", Category = System,
                Description = "Web cache used by Windows components and older apps.",
                Roots = [@"%LocalAppData%\Microsoft\Windows\INetCache"], MinAge = TimeSpan.Zero, DefaultChecked = true,
            },
            new FolderRule
            {
                Id = "win.d3dcache", Name = "DirectX shader cache", Category = System,
                Description = "Compiled graphics shaders. Games and apps rebuild them as needed.",
                Roots = [@"%LocalAppData%\D3DSCache"], MinAge = TimeSpan.Zero, DefaultChecked = true,
            },
            new FolderRule
            {
                Id = "win.prefetch", Name = "Prefetch data", Category = System,
                Description = "Windows uses these files to start programs faster. Removing them may slow the next few starts.",
                Roots = [@"%SystemRoot%\Prefetch"], FilePattern = "*.pf", Recurse = false, RequiresAdmin = true, Risk = RiskLevel.Low,
            },
            new FolderRule
            {
                Id = "win.wudownload", Name = "Windows Update download cache", Category = System,
                Description = "Downloaded update files. Clean only when no update is installing.",
                Roots = [@"%SystemRoot%\SoftwareDistribution\Download"], RequiresAdmin = true, Risk = RiskLevel.Medium,
            },
            new FolderRule
            {
                Id = "win.deliveryopt", Name = "Delivery Optimization cache", Category = System,
                Description = "Update files kept to share with other PCs.",
                Roots = [@"%SystemRoot%\ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache"],
                RequiresAdmin = true, Risk = RiskLevel.Low,
            },
            new FolderRule
            {
                Id = "win.logs", Name = "Old Windows log files", Category = System,
                Description = "Log files in C:\\Windows\\Logs older than 7 days.",
                Roots = [@"%SystemRoot%\Logs"], FilePattern = "*.log", MinAge = TimeSpan.FromDays(7),
                RequiresAdmin = true, Risk = RiskLevel.Low,
            },
            new RecycleBinRule
            {
                Id = "win.recyclebin", Name = "Recycle Bin", Category = System,
                Description = "Permanently deletes the files in the Recycle Bin.", Risk = RiskLevel.Low,
            },

            Chromium("browser.chrome", "Google Chrome cache", @"%LocalAppData%\Google\Chrome\User Data"),
            Chromium("browser.edge", "Microsoft Edge cache", @"%LocalAppData%\Microsoft\Edge\User Data"),
            Chromium("browser.brave", "Brave cache", @"%LocalAppData%\BraveSoftware\Brave-Browser\User Data"),
            Chromium("browser.vivaldi", "Vivaldi cache", @"%LocalAppData%\Vivaldi\User Data"),
            new FolderRule
            {
                Id = "browser.firefox", Name = "Mozilla Firefox cache", Category = Browsers,
                Description = "Cached web pages and images. History, passwords and cookies are not touched.",
                Roots = [@"%LocalAppData%\Mozilla\Firefox\Profiles\*\cache2", @"%LocalAppData%\Mozilla\Firefox\Profiles\*\thumbnails"],
                Mode = EntryMode.WholeRoot, MinAge = TimeSpan.Zero, DefaultChecked = true,
            },

            new FolderRule
            {
                Id = "app.nvidia", Name = "NVIDIA shader caches", Category = Apps,
                Description = "Compiled shaders from the NVIDIA driver. Rebuilt as needed.",
                Roots =
                [
                    @"%LocalAppData%\NVIDIA\DXCache", @"%LocalAppData%\NVIDIA\GLCache",
                    @"%UserProfile%\AppData\LocalLow\NVIDIA\PerDriverVersion\DXCache",
                ],
                Mode = EntryMode.WholeRoot, MinAge = TimeSpan.Zero, Risk = RiskLevel.Low,
            },
            new FolderRule
            {
                Id = "app.teams", Name = "Microsoft Teams (classic) cache", Category = Apps,
                Roots =
                [
                    @"%AppData%\Microsoft\Teams\Cache", @"%AppData%\Microsoft\Teams\Code Cache",
                    @"%AppData%\Microsoft\Teams\GPUCache", @"%AppData%\Microsoft\Teams\Service Worker\CacheStorage",
                ],
                Mode = EntryMode.WholeRoot, MinAge = TimeSpan.Zero, Risk = RiskLevel.Low,
            },
            new FolderRule
            {
                Id = "app.teams2", Name = "Microsoft Teams cache", Category = Apps,
                Description = "Cached pages, scripts and graphics of the new Teams app. You stay signed in.",
                Roots =
                [
                    .. WebCaches(@"%LocalAppData%\Packages\MSTeams_8wekyb3d8bbwe\LocalCache\Microsoft\MSTeams\EBWebView\*"),
                    .. WebCaches(@"%LocalAppData%\Packages\MSTeams_8wekyb3d8bbwe\LocalCache\Microsoft\MSTeams\EBWebView"),
                ],
                Mode = EntryMode.WholeRoot, MinAge = TimeSpan.Zero, Risk = RiskLevel.Low,
            },
            new FolderRule
            {
                Id = "app.slack", Name = "Slack cache", Category = Apps,
                Description = "Cached files, scripts and graphics. You stay signed in, and messages are kept.",
                Roots =
                [
                    .. WebCaches(@"%AppData%\Slack"),
                    .. WebCaches(@"%LocalAppData%\Packages\com.tinyspeck.slackdesktop_*\LocalCache\Roaming\Slack"), // Store version
                ],
                Mode = EntryMode.WholeRoot, MinAge = TimeSpan.Zero, Risk = RiskLevel.Low,
            },
            new FolderRule
            {
                Id = "app.vscode", Name = "Visual Studio Code cache", Category = Apps,
                Roots =
                [
                    @"%AppData%\Code\Cache", @"%AppData%\Code\CachedData", @"%AppData%\Code\CachedExtensionVSIXs",
                    @"%AppData%\Code\Code Cache", @"%AppData%\Code\GPUCache",
                ],
                Mode = EntryMode.WholeRoot, Risk = RiskLevel.Low,
            },

            new FolderRule
            {
                Id = "dev.visualstudio", Name = "Visual Studio caches", Category = Dev,
                Description = "Visual Studio's component, code analysis and web page caches. It makes them again, so the next start is slower. " +
                              "Settings, extensions and sign-ins are not touched. Close Visual Studio first.",
                Roots =
                [
                    @"%LocalAppData%\Microsoft\VisualStudio\*\ComponentModelCache", @"%LocalAppData%\Microsoft\VisualStudio\Roslyn\Cache",
                    .. WebCaches(@"%LocalAppData%\Microsoft\VisualStudio\WebView2Cache\*\EBWebView\*"),
                    .. WebCaches(@"%LocalAppData%\Microsoft\VisualStudio\WebView2Cache\*\EBWebView"),
                ],
                Mode = EntryMode.WholeRoot, MinAge = TimeSpan.Zero, Risk = RiskLevel.Low,
            },
            new FolderRule
            {
                Id = "dev.npm", Name = "npm cache", Category = Dev,
                Description = "Downloaded npm packages. They are downloaded again when needed.",
                Roots = [@"%LocalAppData%\npm-cache\_cacache"], Mode = EntryMode.WholeRoot, MinAge = TimeSpan.Zero, Risk = RiskLevel.Low,
            },
            new FolderRule
            {
                Id = "dev.nuget", Name = "NuGet HTTP cache", Category = Dev,
                Description = "NuGet's download cache (not the global packages folder).",
                Roots = [@"%LocalAppData%\NuGet\v3-cache", @"%LocalAppData%\NuGet\plugins-cache"],
                Mode = EntryMode.WholeRoot, MinAge = TimeSpan.Zero, Risk = RiskLevel.Low,
            },
            new NuGetPackagesRule
            {
                Id = "dev.nugetpackages", Name = "NuGet packages unused for 90 days", Category = Dev,
                Description = "Package versions in NuGet's global packages folder that nothing has read for 90 days. " +
                              "A project that needs one downloads it again on restore. Packages from local folders are kept.",
                Risk = RiskLevel.Medium,
            },
            new FolderRule
            {
                Id = "dev.pip", Name = "pip cache", Category = Dev,
                Description = "Downloaded Python packages. They are downloaded or built again when needed.",
                Roots =
                [
                    @"%LocalAppData%\pip\cache",
                    @"%LocalAppData%\Packages\PythonSoftwareFoundation.Python.*\LocalCache\Local\pip\cache", // Store version
                ],
                Mode = EntryMode.WholeRoot, MinAge = TimeSpan.Zero, Risk = RiskLevel.Low,
            },
            new FolderRule
            {
                Id = "dev.pyinstaller", Name = "PyInstaller cache", Category = Dev,
                Description = "Files PyInstaller prepared for earlier builds. The next build makes them again.",
                Roots =
                [
                    @"%LocalAppData%\pyinstaller",
                    @"%LocalAppData%\Packages\PythonSoftwareFoundation.Python.*\LocalCache\Local\pyinstaller", // Store version
                ],
                Mode = EntryMode.WholeRoot, MinAge = TimeSpan.Zero, Risk = RiskLevel.Low,
            },
            new FolderRule
            {
                Id = "dev.yarn", Name = "Yarn cache", Category = Dev,
                Roots = [@"%LocalAppData%\Yarn\Cache"], Mode = EntryMode.WholeRoot, MinAge = TimeSpan.Zero, Risk = RiskLevel.Low,
            },
            new FolderRule
            {
                Id = "dev.gradle", Name = "Gradle caches", Category = Dev,
                Description = "Downloaded libraries and build caches. The next build downloads them again and is slow, and it needs a connection.",
                Roots = [@"%UserProfile%\.gradle\caches", @"%GRADLE_USER_HOME%\caches"], MinAge = TimeSpan.Zero, Risk = RiskLevel.Medium,
            },
            new FolderRule
            {
                Id = "dev.gradledist", Name = "Gradle versions (wrapper)", Category = Dev,
                Description = "Gradle versions downloaded by gradlew. A project downloads its version again when you build it.",
                Roots = [@"%UserProfile%\.gradle\wrapper\dists", @"%GRADLE_USER_HOME%\wrapper\dists"], MinAge = TimeSpan.Zero, Risk = RiskLevel.Low,
            },
            new FolderRule
            {
                Id = "dev.ide", Name = "JetBrains and Android Studio caches", Category = Dev,
                Description = "Caches, indexes and logs of every version. Projects are indexed again when you open them. " +
                              "Local History, settings and plugins are not touched. Close the IDE first.",
                Roots =
                [
                    @"%LocalAppData%\JetBrains\*20??.*\caches", @"%LocalAppData%\JetBrains\*20??.*\index", @"%LocalAppData%\JetBrains\*20??.*\log",
                    @"%LocalAppData%\Google\AndroidStudio*\caches", @"%LocalAppData%\Google\AndroidStudio*\index", @"%LocalAppData%\Google\AndroidStudio*\log",
                ],
                Mode = EntryMode.WholeRoot, MinAge = TimeSpan.Zero, Risk = RiskLevel.Low,
            },
        };

        return rules;
    }

    /// <summary>The cache folders of an app built on Chromium (Electron, WebView2).</summary>
    private static string[] WebCaches(string folder) =>
    [
        .. new[]
        {
            "Cache", "Code Cache", "GPUCache", "GPUPersistentCache", "DawnCache", "DawnGraphiteCache", "DawnWebGPUCache",
            "ShaderCache", "GrShaderCache", @"Service Worker\CacheStorage",
        }.Select(name => $@"{folder}\{name}"),
    ];

    private static FolderRule Chromium(string id, string name, string userData) => new()
    {
        Id = id,
        Name = name,
        Category = Browsers,
        Description = "Cached web pages, scripts and graphics. History, passwords and cookies are not touched. " +
                      "Close the browser first for the best result.",
        Roots =
        [
            userData + @"\*\Cache",
            userData + @"\*\Code Cache",
            userData + @"\*\GPUCache",
            userData + @"\*\Service Worker\CacheStorage",
            userData + @"\ShaderCache",
            userData + @"\GrShaderCache",
        ],
        Mode = EntryMode.WholeRoot,
        MinAge = TimeSpan.Zero,
        DefaultChecked = true,
    };
}
