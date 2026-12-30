using System.Text;

namespace PowerForge;

/// <summary>How the prototype packages a dynamic script.</summary>
internal sealed record PowerShellDynamicBuildOptions(string SourcePath, string OutputDirectory, bool NativeAot = false, bool SelfContained = false)
{
    /// <summary>An .ico file, or a square .png picture.</summary>
    internal string? Icon { get; init; }

    /// <summary>The program's version. Without one, the version in the script's PSScriptInfo is used.</summary>
    internal string? Version { get; init; }

    /// <summary>Starts without a console window.</summary>
    internal bool NoConsole { get; init; }

    /// <summary>Windows asks for administrator rights when the program starts, as it does when the script requires them.</summary>
    internal bool Administrator { get; init; }
}

/// <summary>Writes the generated project for a dynamic script and publishes it with the installed .NET SDK.</summary>
internal static class PowerShellDynamicExecutableBuilder
{
    private const string ResourcePrefix = "PowerForge.PowerShell.Compilation.Dynamic.";

    /// <summary>Types that built-in commands and language features return, whose members a script can read by name.</summary>
    private static readonly Type[] AlwaysKept =
    {
        typeof(string), typeof(int), typeof(long), typeof(double), typeof(decimal), typeof(bool), typeof(char), typeof(DateTime), typeof(TimeSpan), typeof(Array),
        typeof(System.Collections.Hashtable), typeof(System.Collections.Specialized.OrderedDictionary), typeof(System.Collections.DictionaryEntry), typeof(Exception), typeof(Type), typeof(FileInfo), typeof(DirectoryInfo), typeof(Version), typeof(System.Numerics.BigInteger),
        typeof(System.Text.RegularExpressions.Match), typeof(System.Text.RegularExpressions.Group), typeof(System.Text.RegularExpressions.Capture)
    };

    private static readonly (string[] Uses, Type[] Types)[] Returned =
    {
        (new[] { "\"Get-Process\"", "\"Start-Process\"", "\"Stop-Process\"" }, new[] { typeof(System.Diagnostics.Process) }),
        (new[] { "\"Invoke-WebRequest\"", "\"Invoke-RestMethod\"" }, new[] { typeof(System.Net.Http.HttpResponseMessage), typeof(System.Net.Http.HttpRequestException), typeof(System.Net.HttpStatusCode), typeof(Uri), typeof(System.Xml.XmlDocument) }),
        (new[] { "\"Select-Xml\"" }, new[] { typeof(System.Xml.XmlDocument), typeof(System.Xml.XmlElement), typeof(System.Xml.XmlAttribute) }),
        (new[] { "-SecureString\"", "-Credential\"", "\"Read-Host\"" }, new[] { typeof(System.Security.SecureString), typeof(System.Net.NetworkCredential) }),
        (new[] { "System.IO.Compression.ZipFile" }, new[] { typeof(System.IO.Compression.ZipArchive), typeof(System.IO.Compression.ZipArchiveEntry) }),
        (new[] { "HKLM:", "HKCU:", "Registry::" }, new[] { typeof(Microsoft.Win32.RegistryKey) }),
        (new[] { "Culture\"" }, new[] { typeof(System.Globalization.CultureInfo) }),
        (new[] { "\"Get-TimeZone\"" }, new[] { typeof(TimeZoneInfo) })
    };

    internal static async Task<string> BuildAsync(PowerShellDynamicCompilation compilation, PowerShellDynamicBuildOptions options, string workspace, CancellationToken cancellationToken = default)
    {
        if (!compilation.Succeeded) throw new InvalidOperationException("The script has constructs that cannot be compiled.");
        if (options.NativeAot && new[] { "Get-CimInstance", "Get-CimAssociatedInstance", "Invoke-CimMethod", "Get-HotFix" }.FirstOrDefault(command => compilation.Source.Contains($"CommandStage.Run(\"{command}\"", StringComparison.Ordinal)) is { } managed) throw new InvalidOperationException($"{managed} is not available in a native build. Build the script without the native option.");
        if (options.NativeAot && compilation.Source.Contains("Com.New(", StringComparison.Ordinal)) throw new InvalidOperationException("New-Object -ComObject is not available in a native build. Build the script without the native option.");
        Directory.CreateDirectory(workspace);
        var name = Path.GetFileNameWithoutExtension(options.SourcePath);
        WriteProject(compilation, options, workspace, name);
        return await PublishAsync(options, workspace, name, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Packages a script together with PowerShell and the modules it imports.</summary>
    internal static async Task<string> BuildAsync(PowerShellHostedScript script, PowerShellDynamicBuildOptions options, string workspace, CancellationToken cancellationToken = default)
    {
        if (!script.Succeeded) throw new InvalidOperationException("The script cannot be packaged.");
        if (options.NativeAot) throw new InvalidOperationException("A native executable cannot contain PowerShell.");
        if (options.SelfContained && script.StartsJobs && !script.WindowsPowerShell) throw new InvalidOperationException("Start-Job runs PowerShell as a second program, which needs the installed .NET runtime. Build without --self-contained, or use Start-ThreadJob.");
        Directory.CreateDirectory(workspace);
        var name = Path.GetFileNameWithoutExtension(options.SourcePath);
        if (script.WindowsPowerShell) WriteWindowsProject(script, options, workspace, name);
        else WriteProject(script, options, workspace, name);
        return await PublishAsync(options, workspace, name, cancellationToken, script.WindowsPowerShell).ConfigureAwait(false);
    }

    private static async Task<string> PublishAsync(PowerShellDynamicBuildOptions options, string workspace, string name, CancellationToken cancellationToken, bool anyProcessor = false)
    {
        var rid = PowerShellCompiler.GetDefaultExecutableRuntimeIdentifier();
        // Publishing removes what an earlier build from the same workspace wrote, so the result is copied out of it.
        var published = Path.Combine(Path.GetFullPath(workspace), "publish");
        var arguments = new List<string> { "publish", name + ".csproj", "-c", "Release", "-o", published, "-nologo", "-v", "q" };
        if (!anyProcessor) arguments.AddRange(new[] { "-r", rid });
        var run = await new ProcessRunner().RunAsync(PowerShellCompilationSdkProcessEnvironment.CreateInheritedRequest(workspace, arguments, TimeSpan.FromMinutes(10), options.NativeAot ? LinkerPath() : null), cancellationToken).ConfigureAwait(false);
        if (!run.Succeeded) throw new InvalidOperationException("The generated project did not build." + Environment.NewLine + run.StdOut + run.StdErr);
        var program = name + (rid.StartsWith("win", StringComparison.Ordinal) ? ".exe" : string.Empty);
        var result = Path.Combine(Directory.CreateDirectory(Path.GetFullPath(options.OutputDirectory)).FullName, program);
        // An interrupted copy must not damage the program of an earlier build.
        var part = result + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.Copy(Path.Combine(published, program), part);
            File.Move(part, result, overwrite: true);
        }
        finally { File.Delete(part); }
        return result;
    }

    /// <summary>Finding the C++ linker needs a program of the Visual Studio installer that is usually not on PATH.</summary>
    private static Dictionary<string, string?>? LinkerPath()
    {
        var installer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft Visual Studio", "Installer");
        return OperatingSystem.IsWindows() && Directory.Exists(installer) ? new() { ["PATH"] = Environment.GetEnvironmentVariable("PATH") + Path.PathSeparator + installer } : null;
    }

    private static void WriteProject(PowerShellDynamicCompilation compilation, PowerShellDynamicBuildOptions options, string workspace, string name)
    {
        var assembly = typeof(PowerShellDynamicExecutableBuilder).Assembly;
        // A chosen workspace can hold the code of an earlier build that contained PowerShell, so each file is named.
        var sources = new List<string> { "CompiledScript.cs", "KeptTypes.cs", "Windowless.cs" };
        foreach (var resource in assembly.GetManifestResourceNames().Where(static item => item.StartsWith(ResourcePrefix, StringComparison.Ordinal)))
        {
            using var stream = assembly.GetManifestResourceStream(resource)!;
            using var file = File.Create(Path.Combine(workspace, resource.Substring(ResourcePrefix.Length)));
            stream.CopyTo(file);
            sources.Add(resource.Substring(ResourcePrefix.Length));
        }
        File.WriteAllText(Path.Combine(workspace, "CompiledScript.cs"), compilation.Source);
        WriteCode(workspace, "Windowless.cs");
        for (var index = 0; index < compilation.Code.Count; index++)
        {
            sources.Add($"AddType{index + 1}.cs");
            File.WriteAllText(Path.Combine(workspace, sources[sources.Count - 1]), "#nullable disable\n#pragma warning disable\n#line 1 \"Add-Type\"\n" + compilation.Code[index]);
        }
        // These commands return objects whose type the script does not name.
        var kept = Kept(compilation.NamedTypes.Concat(Returned.Where(item => item.Uses.Any(name => compilation.Source.Contains(name, StringComparison.Ordinal))).SelectMany(static item => item.Types)));
        File.WriteAllText(Path.Combine(workspace, "Roots.xml"), Roots(kept, name, compilation.CodeTypes));
        File.WriteAllText(Path.Combine(workspace, "KeptTypes.cs"), "namespace PowerForge.Generated.Dynamic;\n\ninternal static class KeptTypes\n{\n    internal static readonly HashSet<string> Names = new()\n    {\n" +
            string.Concat(kept.Select(static type => "        " + PowerShellCSharpLiteral.QuoteString(type.FullName!) + ",\n")) + "    };\n}\n");
        var native = options.NativeAot ? "true" : "false";
        File.WriteAllText(Path.Combine(workspace, name + ".csproj"), $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                {PowerShellDynamicProgram.Properties(options, workspace, name)}
                <TargetFramework>net10.0</TargetFramework>
                <AssemblyName>{System.Security.SecurityElement.Escape(name)}</AssemblyName>
                <RootNamespace>PowerForge.Compiled</RootNamespace>
                <Nullable>enable</Nullable>
                <ImplicitUsings>enable</ImplicitUsings>
                <LangVersion>latest</LangVersion>
                <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
                <PublishAot>{native}</PublishAot>
                <SelfContained>{(options.NativeAot || options.SelfContained ? "true" : "false")}</SelfContained>
                <PublishSingleFile>{(options.NativeAot ? "false" : "true")}</PublishSingleFile>
                <DebugType>none</DebugType>
                <SatelliteResourceLanguages>en</SatelliteResourceLanguages>
                <TieredPGO>true</TieredPGO>
                <!-- Hints about the runtime would hide a mistake in the code of the script. -->
                <EnableNETAnalyzers>false</EnableNETAnalyzers>
                <!-- What the script can reach by name is kept by Roots.xml. -->
                <SuppressTrimAnalysisWarnings>true</SuppressTrimAnalysisWarnings>
                <EnableAotAnalyzer>false</EnableAotAnalyzer>
              </PropertyGroup>
              <ItemGroup>
                <Compile Include="{string.Join(";", sources)}" />
                <TrimmerRootDescriptor Include="Roots.xml" />
              </ItemGroup>
            </Project>
            """);
        Isolate(workspace);
    }

    private static void WriteProject(PowerShellHostedScript script, PowerShellDynamicBuildOptions options, string workspace, string name)
    {
        WriteScripts(script, options, workspace, workspace, "PackagedPowerShell.cs");
        var system = PowerShellCompiler.GetDefaultExecutableRuntimeIdentifier().StartsWith("win", StringComparison.Ordinal) ? "win" : "unix";
        File.WriteAllText(Path.Combine(workspace, name + ".csproj"), $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                {PowerShellDynamicProgram.Properties(options, workspace, name)}
                <TargetFramework>{(script.HasWindows ? "net10.0-windows" : "net10.0")}</TargetFramework>
                <AssemblyName>{System.Security.SecurityElement.Escape(name)}</AssemblyName>
                <RootNamespace>PowerForge.Compiled</RootNamespace>
                <Nullable>enable</Nullable>
                <ImplicitUsings>enable</ImplicitUsings>
                <EnableDefaultItems>false</EnableDefaultItems>
                <PublishSingleFile>true</PublishSingleFile>
                <SelfContained>{(options.SelfContained ? "true" : "false")}</SelfContained>
                <IncludeAllContentForSelfExtract>true</IncludeAllContentForSelfExtract>
                <!-- The PowerShell libraries on NuGet aren't precompiled, which more than doubles the start time. -->
                <PublishReadyToRun>true</PublishReadyToRun>
                <EnableCompressionInSingleFile>{(options.SelfContained ? "true" : "false")}</EnableCompressionInSingleFile>
                <DebugType>none</DebugType>
                <SatelliteResourceLanguages>en</SatelliteResourceLanguages>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Microsoft.PowerShell.SDK" Version="{PowerShellCompilationGeneratedPackageCatalog.GetVersion("Microsoft.PowerShell.SDK")}" />
                <PackageReference Include="System.Security.Cryptography.Xml" Version="{PowerShellCompilationGeneratedPackageCatalog.GetVersion("System.Security.Cryptography.Xml")}" />
                <FrameworkReference Include="Microsoft.WindowsDesktop.App" Condition="'{script.HasWindows}' == 'True'" />
                <Compile Include="HostedScript.cs;Windowless.cs;PackagedPowerShell.cs" />
                <EmbeddedResource Include="Files.txt;Data.txt;Folders.txt;Programs.txt" LogicalName="%(Filename)%(Extension)" />
                <Content Include="ScriptModules/**/*;ScriptFiles/**/*;ScriptData/**/*" CopyToPublishDirectory="Always" />
              </ItemGroup>
              <!-- Start-Job runs the pwsh program of the PowerShell it is in. This one starts the same library as the executable. -->
              <Target Name="AddPowerShellForJobs" AfterTargets="ComputeResolvedFilesToPublishList" DependsOnTargets="_GetAppHostPaths;_CreateAppHost" Condition="'{script.StartsJobs}' == 'True'">
                <ItemGroup>
                  <ResolvedFileToPublish Include="$(AppHostIntermediatePath)" RelativePath="pwsh$(_NativeExecutableExtension)" />
                </ItemGroup>
              </Target>
              <!-- Precompiling takes most of the build time, so only what every start loads gets it. -->
              <Target Name="PrecompilePowerShellOnly" BeforeTargets="PrepareReadyToRunFiles;_PrepareForReadyToRunCompilation">
                <ItemGroup>
                  <_LeftAsIs Include="@(ResolvedFileToPublish->'%(Filename)%(Extension)')" Condition="'%(Extension)' == '.dll' And '%(Filename)' != 'System.Management.Automation' And '%(Filename)' != 'Microsoft.PowerShell.ConsoleHost' And '%(Filename)' != 'Microsoft.PowerShell.Commands.Management' And '%(Filename)' != 'Microsoft.PowerShell.Commands.Utility' And '%(Filename)' != 'Microsoft.PowerShell.Security' And '%(Filename)' != 'Microsoft.PowerShell.CoreCLR.Eventing' And '%(Filename)' != 'Microsoft.Management.Infrastructure' And '%(Filename)' != 'Newtonsoft.Json'" />
                  <PublishReadyToRunExclude Include="@(_LeftAsIs)" />
                </ItemGroup>
              </Target>
              <!-- PowerShell looks for its own modules beside its libraries, while the package keeps them by platform. -->
              <Target Name="PlacePowerShellModules" AfterTargets="ComputeResolvedFilesToPublishList">
                <ItemGroup>
                  <_PlatformModule Include="@(ResolvedFileToPublish)" Condition="$([System.String]::Copy('%(ResolvedFileToPublish.RelativePath)').Replace('\', '/').StartsWith('runtimes/')) And $([System.String]::Copy('%(ResolvedFileToPublish.RelativePath)').Replace('\', '/').Contains('/Modules/'))" />
                  <ResolvedFileToPublish Remove="@(_PlatformModule)" />
                  <_OwnModule Include="@(_PlatformModule)" Condition="$([System.String]::Copy('%(_PlatformModule.RelativePath)').Replace('\', '/').StartsWith('runtimes/{system}/lib/net10.0/'))" />
                  <ResolvedFileToPublish Include="@(_OwnModule)" RelativePath="$([System.String]::Copy('%(_OwnModule.RelativePath)').Replace('\', '/').Replace('runtimes/{system}/lib/net10.0/', ''))" />
                </ItemGroup>
              </Target>
            </Project>
            """);
        Isolate(workspace);
    }

    /// <summary>Writes the program's code, and the scripts and modules that are extracted when it starts.</summary>
    private static void WriteScripts(PowerShellHostedScript script, PowerShellDynamicBuildOptions options, string workspace, string content, string starter)
    {
        foreach (var code in new[] { "HostedScript.cs", "Windowless.cs", starter }) WriteCode(workspace, code);
        // Windows PowerShell reads a file without a mark in the machine's code page.
        var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
        Directory.CreateDirectory(content);
        // A chosen workspace can hold the files and modules of an earlier build.
        var files = Path.Combine(content, "ScriptFiles");
        if (Directory.Exists(files)) Directory.Delete(files, recursive: true);
        var all = script.Files.Prepend(new PowerShellHostedFile(0, Path.GetFullPath(options.SourcePath), script.Source)).ToArray();
        // Files.txt tells the program where each file was, seen from the script.
        File.WriteAllText(Path.Combine(workspace, "Files.txt"), string.Join("\n", all.Select(file => Path.GetRelativePath(Path.GetDirectoryName(all[0].Path)!, file.Path).Replace('\\', '/'))));
        foreach (var file in all) File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(files, $"{file.Number}")).FullName, Path.GetFileName(file.Path)), file.Source, encoding);
        // Data.txt does the same for the files that the scripts read, after the name each has in the package.
        File.WriteAllText(Path.Combine(workspace, "Data.txt"), string.Join("\n", script.Included.Select(data => Path.GetFileName(data.Path) + "/" + Path.GetRelativePath(Path.GetDirectoryName(all[0].Path)!, data.Path).Replace('\\', '/'))));
        var included = Path.Combine(content, "ScriptData");
        if (Directory.Exists(included)) Directory.Delete(included, recursive: true);
        // An included folder can hold the folder of the build. A file with a name of its own tells which one that is, however its path is written.
        var mark = Path.Combine(workspace, Guid.NewGuid().ToString("N"));
        File.WriteAllText(mark, "");
        try { foreach (var data in script.Included) CopyData(data.Path, Path.Combine(included, $"{data.Number}", Path.GetFileName(data.Path)), Path.GetFileName(mark)); }
        finally { File.Delete(mark); }
        File.WriteAllText(Path.Combine(workspace, "Folders.txt"), !Directory.Exists(included) ? "" : string.Join("\n", Directory.EnumerateDirectories(included, "*", SearchOption.AllDirectories).Where(static folder => !Directory.EnumerateFileSystemEntries(folder).Any()).Select(folder => Path.GetRelativePath(included, folder).Replace('\\', '/'))));
        var modules = Path.Combine(content, "ScriptModules");
        if (Directory.Exists(modules)) Directory.Delete(modules, recursive: true);
        foreach (var module in script.Modules) CopyModule(module.Folder, Path.Combine(modules, module.Name), module.Folder, script.WindowsPowerShell);
        foreach (var file in script.Files.Where(static item => item.IsModule)) File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(modules, Path.GetFileNameWithoutExtension(file.Path))).FullName, Path.GetFileName(file.Path)), file.Source, encoding);
        // Programs.txt names the files that can be run, which a package doesn't keep.
        File.WriteAllText(Path.Combine(workspace, "Programs.txt"), OperatingSystem.IsWindows() ? "" : string.Join("\n", new[] { included, modules }.Where(Directory.Exists)
            .SelectMany(static folder => Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)).Where(static file => !OperatingSystem.IsWindows() && (File.GetUnixFileMode(file) & UnixFileMode.UserExecute) != 0).Select(file => Path.GetRelativePath(content, file))));
    }

    private static void WriteCode(string workspace, string code)
    {
        using var program = typeof(PowerShellDynamicExecutableBuilder).Assembly.GetManifestResourceStream("PowerForge.PowerShell.Compilation.DynamicHost." + code)!;
        using var copy = File.Create(Path.Combine(workspace, code));
        program.CopyTo(copy);
    }

    /// <summary>Copies an included file or folder, without the folder of the build, which can be inside it.</summary>
    private static void CopyData(string from, string to, string mark)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        if (File.Exists(from)) { File.Copy(from, to); return; }
        if (File.Exists(Path.Combine(from, mark))) return;
        Directory.CreateDirectory(to);
        foreach (var item in new DirectoryInfo(from).EnumerateFileSystemInfos())
            if ((item.Attributes & FileAttributes.ReparsePoint) == 0) CopyData(item.FullName, Path.Combine(to, item.Name), mark);
    }

    private static void CopyModule(string from, string to, string root, bool windows)
    {
        Directory.CreateDirectory(to);
        foreach (var file in new DirectoryInfo(from).EnumerateFiles())
            if (!file.Name.StartsWith(".", StringComparison.Ordinal) && (file.Attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) == 0) file.CopyTo(Path.Combine(to, file.Name));
        foreach (var folder in new DirectoryInfo(from).EnumerateDirectories())
        {
            if (folder.Name.StartsWith(".", StringComparison.Ordinal) || (folder.Attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) != 0) continue;
            // Libraries for the other PowerShell, which this one never loads.
            if (folder.Name == (windows ? "Core" : "Default") && folder.Parent!.Name == "Lib" && folder.Parent.Parent!.FullName == new DirectoryInfo(root).FullName && Directory.Exists(Path.Combine(from, windows ? "Default" : "Core"))) continue;
            CopyModule(folder.FullName, Path.Combine(to, folder.Name), root, windows);
        }
    }

    /// <summary>Windows PowerShell is already there, so the program only needs the script, its modules and a few lines to start it.</summary>
    private static void WriteWindowsProject(PowerShellHostedScript script, PowerShellDynamicBuildOptions options, string workspace, string name)
    {
        var payload = Path.Combine(workspace, "payload");
        if (Directory.Exists(payload)) Directory.Delete(payload, recursive: true);
        WriteScripts(script, options, workspace, payload, "WindowsPowerShell.cs");
        var archive = Path.Combine(workspace, "Payload.zip");
        File.Delete(archive);
        System.IO.Compression.ZipFile.CreateFromDirectory(payload, archive);
        using (var content = File.OpenRead(archive)) File.WriteAllText(Path.Combine(workspace, "Payload.id"), Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(content)).Substring(0, 16).ToLowerInvariant());
        File.WriteAllText(Path.Combine(workspace, name + ".csproj"), $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                {PowerShellDynamicProgram.Properties(options, workspace, name)}
                <TargetFramework>net472</TargetFramework>
                <AssemblyName>{System.Security.SecurityElement.Escape(name)}</AssemblyName>
                <RootNamespace>PowerForge.Compiled</RootNamespace>
                <Nullable>enable</Nullable>
                <LangVersion>latest</LangVersion>
                <EnableDefaultItems>false</EnableDefaultItems>
                <PlatformTarget>AnyCPU</PlatformTarget>
                <Prefer32Bit>false</Prefer32Bit>
                <!-- powershell.exe names no .NET version, so .NET keeps some older behavior for it. -->
                <GenerateTargetFrameworkAttribute>false</GenerateTargetFrameworkAttribute>
                <DebugType>none</DebugType>
                <!-- Without settings of its own, the program is one file. -->
                <GenerateSupportedRuntime>false</GenerateSupportedRuntime>
                <AutoGenerateBindingRedirects>false</AutoGenerateBindingRedirects>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Microsoft.NETFramework.ReferenceAssemblies" Version="{PowerShellCompilationGeneratedPackageCatalog.GetVersion("Microsoft.NETFramework.ReferenceAssemblies")}" PrivateAssets="all" />
                <PackageReference Include="Microsoft.PowerShell.5.ReferenceAssemblies" Version="{PowerShellCompilationGeneratedPackageCatalog.GetVersion("Microsoft.PowerShell.5.ReferenceAssemblies")}" ExcludeAssets="runtime" PrivateAssets="all" />
                <Reference Include="System.IO.Compression;System.IO.Compression.FileSystem" />
                <Compile Include="HostedScript.cs;Windowless.cs;WindowsPowerShell.cs" />
                <EmbeddedResource Include="Files.txt;Data.txt;Folders.txt;Payload.zip;Payload.id" LogicalName="%(Filename)%(Extension)" />
              </ItemGroup>
            </Project>
            """);
        Isolate(workspace);
    }

    /// <summary>Keeps settings from a parent folder out of the generated project.</summary>
    private static void Isolate(string workspace)
    {
        File.WriteAllText(Path.Combine(workspace, "Directory.Build.props"), "<Project />");
        File.WriteAllText(Path.Combine(workspace, "Directory.Build.targets"), "<Project />");
        File.WriteAllText(Path.Combine(workspace, "Directory.Packages.props"), "<Project />");
    }

    /// <summary>The types a script names, and the types their public members return.</summary>
    private static Type[] Kept(IEnumerable<Type> named)
    {
        var result = new HashSet<Type>(named.Concat(AlwaysKept).Select(static type => type.IsGenericType ? type.GetGenericTypeDefinition() : type));
        foreach (var type in result.ToArray())
            foreach (var member in type.GetMembers(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static))
            {
                var returned = member switch
                {
                    System.Reflection.PropertyInfo property => property.PropertyType,
                    System.Reflection.FieldInfo field => field.FieldType,
                    System.Reflection.MethodInfo method => method.ReturnType,
                    _ => null
                };
                while (returned is { HasElementType: true }) returned = returned.GetElementType();
                if (returned is null || returned.IsGenericParameter || returned == typeof(void)) continue;
                if (returned.IsGenericType) returned = returned.GetGenericTypeDefinition();
                if (returned.IsPublic && !returned.IsInterface) result.Add(returned);
            }
        return result.Where(static type => type.FullName is not null).OrderBy(static type => type.FullName, StringComparer.Ordinal).ToArray();
    }

    private static string Roots(IEnumerable<Type> kept, string assemblyName, IEnumerable<string> own)
    {
        var result = new StringBuilder("<linker>\n");
        // Scripts also read the members of errors and object properties, which the runtime itself defines.
        result.Append("  <assembly fullname=\"").Append(System.Security.SecurityElement.Escape(assemblyName)).Append("\">\n");
        foreach (var type in new[] { "PsErrorRecord", "PsWarningRecord", "PsVerboseRecord", "PsDebugRecord", "PsInformationRecord", "PsHostInformationMessage", "PsPathInfo", "PsFileHash", "PsVariable", "PsMatchInfo", "PsCmdlet", "PsInvocation", "PsCommandInfo", "PsObjectView", "PsPropertyList", "PsProperty", "RuntimeException", "MethodInvocationException", "PsErrorDetails", "PsErrorCategoryInfo", "PsReference", "NullString", "ActionPreference", "PsEngine", "PsSessionState", "PsPathCalls", "PsVariableCalls", "ErrorCategory", "PSCredential", "PsWebResponse", "WebRequestSession", "HttpResponseException", "PsDrive", "PsHost", "PsHostUI", "PsHostRawUI", "PsSize", "PsPoint", "PsKey", "CimInstance", "CimClass", "CimSystemProperties", "CimProperties", "CimProperty", "CimException", "ServiceController", "ServiceControllerStatus", "ServiceStartMode", "ServiceStartupType", "ServiceType", "ServiceCommandException", "ServiceTimeoutException" })
            result.Append("    <type fullname=\"PowerForge.Generated.Dynamic.").Append(type).Append("\" preserve=\"all\" />\n");
        result.Append("    <type fullname=\"PowerForge.Compiled.Types.*\" preserve=\"all\" />\n");
        foreach (var type in own) result.Append("    <type fullname=\"").Append(type).Append("\" preserve=\"all\" />\n");
        result.Append("  </assembly>\n");
        foreach (var group in kept.GroupBy(static type => type.Assembly.GetName().Name))
        {
            result.Append("  <assembly fullname=\"").Append(group.Key).Append("\">\n");
            foreach (var type in group) result.Append("    <type fullname=\"").Append(System.Security.SecurityElement.Escape(type.FullName!)).Append("\" preserve=\"all\" />\n");
            result.Append("  </assembly>\n");
        }
        return result.Append("</linker>\n").ToString();
    }
}
