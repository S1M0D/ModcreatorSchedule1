using System.Diagnostics;
using System.IO;
using System.Text;
using Schedule1ModdingTool.Models;
using Schedule1ModdingTool.Services.CodeGeneration.Orchestration;
using Schedule1ModdingTool.Utils;

namespace Schedule1ModdingTool.Services
{
    /// <summary>
    /// Generates complete mod project structure with .csproj, Core.cs, Constants.cs, and quest files
    /// </summary>
    public class ModProjectGeneratorService
    {
        private readonly CodeGenerationOrchestrator _codeGenService;

        public ModProjectGeneratorService()
        {
            _codeGenService = new CodeGenerationOrchestrator();
        }

        /// <summary>
        /// Generates a complete mod project from a QuestProject
        /// </summary>
        public ModProjectGenerationResult GenerateModProject(QuestProject project, string outputDirectory, ModSettings? settings = null)
        {
            if (project == null) throw new ArgumentNullException(nameof(project));
            if (string.IsNullOrWhiteSpace(outputDirectory)) throw new ArgumentException("Output directory cannot be empty", nameof(outputDirectory));

            var result = new ModProjectGenerationResult();
            foreach (var kindGroup in project.Items.Where(item => item.ItemType == ItemKindOption.CustomDrug)
                         .GroupBy(item => item.ProductKindId, StringComparer.OrdinalIgnoreCase))
            {
                var settingsCount = kindGroup.Select(item => (
                        item.EnableCustomProductMixing,
                        Map: item.EnableCustomProductMixing ? item.CustomProductMixingMap : default,
                        Color: item.EnableCustomProductMixing && item.UsePropertyColorMixing))
                    .Distinct().Count();
                if (settingsCount > 1)
                {
                    result.ErrorMessage = $"Custom products using kind '{kindGroup.Key}' have different mixing settings. Give them separate Product Kind IDs or make their mixing settings match.";
                    result.Errors.Add(result.ErrorMessage);
                    return result;
                }
            }
            var duplicateRecipeId = project.Items
                .Where(item => item.SupportsChemistryRecipes)
                .SelectMany(item => item.ChemistryRecipes)
                .Select(recipe => recipe.RecipeId?.Trim())
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .GroupBy(id => id!, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault(group => group.Count() > 1);
            if (duplicateRecipeId != null)
            {
                result.ErrorMessage = $"Production recipe ID '{duplicateRecipeId.Key}' is used more than once. Give each recipe its own stable ID.";
                result.Errors.Add(result.ErrorMessage);
                return result;
            }
            var modName = MakeSafeIdentifier(project.ProjectName, "GeneratedMod");
            // Use outputDirectory directly - it's already the mod folder created by the wizard
            var modPath = outputDirectory;

            try
            {
                // Create directory structure
                Directory.CreateDirectory(modPath);
                Directory.CreateDirectory(Path.Combine(modPath, "Quests"));
                Directory.CreateDirectory(Path.Combine(modPath, "NPCs"));
                Directory.CreateDirectory(Path.Combine(modPath, "Items"));
                Directory.CreateDirectory(Path.Combine(modPath, "PhoneCalls"));
                Directory.CreateDirectory(Path.Combine(modPath, "Utils"));
                Directory.CreateDirectory(Path.Combine(modPath, "Resources"));
                Directory.CreateDirectory(Path.Combine(modPath, "Models"));

                // Get mod metadata from the first available authored element or defaults
                var firstQuest = project.Quests.FirstOrDefault();
                var firstNpc = project.Npcs.FirstOrDefault();
                var firstItem = project.Items.FirstOrDefault();
                var firstPhoneCall = project.PhoneCalls.FirstOrDefault();
                var firstPhoneApp = project.PhoneApps.FirstOrDefault();
                var hasQuests = project.Quests != null && project.Quests.Any();
                var hasPhoneCalls = project.PhoneCalls != null && project.PhoneCalls.Any();
                var hasPhoneApps = project.PhoneApps != null && project.PhoneApps.Any();
                if (hasPhoneApps)
                {
                    Directory.CreateDirectory(Path.Combine(modPath, "PhoneApps"));
                }

                var discoveredNamespace = firstQuest?.Namespace ?? firstItem?.Namespace ?? firstNpc?.Namespace ?? firstPhoneCall?.Namespace ?? firstPhoneApp?.Namespace;
                
                // Use project namespace if set, otherwise derive from first quest or project name
                string rootNamespace;
                if (!string.IsNullOrWhiteSpace(project.ProjectNamespace))
                {
                    // Project namespace is stored (e.g., "TestMod" or "TestMod.Quests")
                    rootNamespace = TrimElementSuffix(project.ProjectNamespace);
                }
                else
                {
                    // Backward compatibility: derive from the first element or project name
                    var modNamespace = discoveredNamespace ?? (hasQuests 
                        ? $"{MakeSafeIdentifier(project.ProjectName, "GeneratedMod")}.Quests"
                        : MakeSafeIdentifier(project.ProjectName, "GeneratedMod"));
                    rootNamespace = TrimElementSuffix(modNamespace);
                }
                var modAuthor = firstQuest?.ModAuthor ?? firstItem?.ModAuthor ?? firstNpc?.ModAuthor ?? firstPhoneCall?.ModAuthor ?? firstPhoneApp?.ModAuthor ?? settings?.DefaultModAuthor ?? "Quest Creator";
                var modVersion = firstQuest?.ModVersion ?? firstItem?.ModVersion ?? firstNpc?.ModVersion ?? firstPhoneCall?.ModVersion ?? firstPhoneApp?.ModVersion ?? settings?.DefaultModVersion ?? "1.0.0";
                var gameStudio = firstQuest?.GameDeveloper ?? firstItem?.GameDeveloper ?? firstNpc?.GameDeveloper ?? firstPhoneCall?.GameDeveloper ?? firstPhoneApp?.GameDeveloper ?? "TVGS";
                var gameName = firstQuest?.GameName ?? firstItem?.GameName ?? firstNpc?.GameName ?? firstPhoneCall?.GameName ?? firstPhoneApp?.GameName ?? "Schedule I";

                // Generate .csproj file
                GenerateCsprojFile(modPath, modName, project.Resources.Cast<ResourceAsset>().Concat(project.Models), result, settings, includePhoneCalls: hasPhoneCalls, includePhoneApps: hasPhoneApps, includeGlbModels: project.Items.Any(item => item.IsGlbModel));

                // Generate .sln file
                GenerateSolutionFile(modPath, modName, result);

                // Generate Constants.cs
                GenerateConstantsFile(modPath, rootNamespace, modAuthor, modVersion, gameStudio, gameName, result);

                // Generate Core.cs with quest registration
                GenerateCoreFile(modPath, modName, rootNamespace, project, result);

                // Generate quest files
                foreach (var quest in project.Quests ?? Enumerable.Empty<QuestBlueprint>())
                {
                    GenerateQuestFile(modPath, quest, result);
                    GenerateQuestHookFile(modPath, quest, result);
                }

                // Generate NPC files
                foreach (var npc in project.Npcs)
                {
                    GenerateNpcFile(modPath, npc, result);
                    GenerateNpcHookFile(modPath, npc, result);
                }

                // Generate Item files
                foreach (var item in project.Items)
                {
                    GenerateItemFile(modPath, item, result);
                    GenerateItemHookFile(modPath, item, result);
                }

                foreach (var phoneCall in project.PhoneCalls ?? Enumerable.Empty<PhoneCallBlueprint>())
                {
                    GeneratePhoneCallFile(modPath, phoneCall, result);
                    GeneratePhoneCallHookFile(modPath, phoneCall, result);
                }

                foreach (var phoneApp in project.PhoneApps ?? Enumerable.Empty<PhoneAppBlueprint>())
                {
                    GeneratePhoneAppFile(modPath, phoneApp, result);
                    GeneratePhoneAppHookFile(modPath, phoneApp, result);
                }

                // Clean up old generated files that no longer match current NPCs/Quests
                CleanupOldGeneratedFiles(modPath, project, result);

                // Validate and copy resources
                ValidateAndCopyResources(project, modPath, result);

                result.Success = result.Errors.Count == 0;
                if (!result.Success) result.ErrorMessage = string.Join(Environment.NewLine, result.Errors);
                result.OutputPath = modPath;
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.ErrorMessage = ex.Message;
            }

            return result;
        }

        private void GenerateCsprojFile(string modPath, string modName, IEnumerable<ResourceAsset> resources, ModProjectGenerationResult result, ModSettings? settings = null, bool includePhoneCalls = false, bool includePhoneApps = false, bool includeGlbModels = false)
        {
            var csprojPath = Path.Combine(modPath, $"{modName}.csproj");
            var sb = new StringBuilder();

            // Resolve the configured path to the actual game install directory.
            // Users may select the game folder itself, its parent folder, or the exe path.
            var defaultGamePath = GameInstallPathResolver.ResolveOrDefault(settings?.GameInstallPath);
            // Escape backslashes for XML
            var escapedGamePath = defaultGamePath.Replace("\\", "\\\\");
            var managedPath = GameInstallPathResolver.TryResolveManagedAssembliesPath(settings?.ManagedAssembliesPath, defaultGamePath, out var resolvedManagedPath)
                ? resolvedManagedPath
                : null;
            var il2CppPath = GameInstallPathResolver.TryResolveIl2CppAssembliesPath(settings?.Il2CppAssembliesPath, defaultGamePath, out var resolvedIl2CppPath)
                ? resolvedIl2CppPath
                : null;

            sb.AppendLine("<Project Sdk=\"Microsoft.NET.Sdk\">");
            sb.AppendLine("  <PropertyGroup>");
            sb.AppendLine("    <TargetFramework Condition=\"'$(Configuration)'=='Il2cpp'\">net6.0</TargetFramework>");
            sb.AppendLine("    <TargetFramework Condition=\"'$(TargetFramework)'==''\">netstandard2.1</TargetFramework>");
            sb.AppendLine("    <ImplicitUsings>enable</ImplicitUsings>");
            sb.AppendLine($"    <RootNamespace>{modName}</RootNamespace>");
            sb.AppendLine("    <LangVersion>default</LangVersion>");
            sb.AppendLine("    <NeutralLanguage>en-US</NeutralLanguage>");
            sb.AppendLine("    <AllowUnsafeBlocks>True</AllowUnsafeBlocks>");
            sb.AppendLine("    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>");
            sb.AppendLine("    <Configurations>CrossCompat;Il2cpp</Configurations>");
            sb.AppendLine("    <Nullable>enable</Nullable>");
            sb.AppendLine("  </PropertyGroup>");
            sb.AppendLine();
            sb.AppendLine("  <!-- IL2CPP build uses only generated IL2CPP assemblies and MelonLoader net6. -->");
            sb.AppendLine("  <PropertyGroup Condition=\"'$(Configuration)'=='Il2cpp'\">");
            sb.AppendLine("    <DefineConstants>IL2CPP</DefineConstants>");
            sb.AppendLine($"    <AssemblyName>{modName}</AssemblyName>");
            sb.AppendLine($"    <GamePath Condition=\"'$(GamePath)'==''\">{System.Security.SecurityElement.Escape(defaultGamePath)}</GamePath>");
            sb.AppendLine(il2CppPath != null
                ? $"    <ManagedPath Condition=\"'$(ManagedPath)'==''\">{System.Security.SecurityElement.Escape(il2CppPath)}</ManagedPath>"
                : "    <ManagedPath Condition=\"'$(ManagedPath)'==''\">$(GamePath)\\MelonLoader\\Il2CppAssemblies</ManagedPath>");
            sb.AppendLine("    <MelonLoaderPath Condition=\"'$(MelonLoaderPath)'==''\">$(GamePath)\\MelonLoader\\net6</MelonLoaderPath>");
            sb.AppendLine("  </PropertyGroup>");
            sb.AppendLine();
            sb.AppendLine("  <!-- CrossCompat configuration -->");
            sb.AppendLine("  <PropertyGroup Condition=\"'$(Configuration)'=='CrossCompat'\">");
            sb.AppendLine("    <DefineConstants>CROSS_COMPAT</DefineConstants>");
            sb.AppendLine($"    <AssemblyName>{modName}</AssemblyName>");
            sb.AppendLine("    <!-- Configure these paths to point to your Schedule One Mono installation -->");
            sb.AppendLine($"    <GamePath Condition=\"'$(GamePath)'==''\">{escapedGamePath}</GamePath>");
            sb.AppendLine(managedPath != null
                ? $"    <ManagedPath Condition=\"'$(ManagedPath)'==''\">{System.Security.SecurityElement.Escape(managedPath)}</ManagedPath>"
                : "    <ManagedPath Condition=\"'$(ManagedPath)'==''\">$(GamePath)\\Schedule I_Data\\Managed</ManagedPath>");
            sb.AppendLine("    <MelonLoaderPath Condition=\"'$(MelonLoaderPath)'==''\">$(GamePath)\\MelonLoader\\net35</MelonLoaderPath>");
            sb.AppendLine("  </PropertyGroup>");
            sb.AppendLine();
            var customS1ApiPath = settings?.S1ApiDllPath?.Trim();
            var useCustomS1Api = !string.IsNullOrWhiteSpace(customS1ApiPath);
            if (useCustomS1Api)
            {
                customS1ApiPath = customS1ApiPath!.Replace("\\", "\\\\");
            }

            sb.AppendLine("  <ItemGroup Condition=\"'$(Configuration)'!='Il2cpp'\">");
            if (useCustomS1Api)
            {
                sb.AppendLine("    <!-- Using manually supplied S1API.dll -->");
                sb.AppendLine("    <Reference Include=\"S1API\">");
                sb.AppendLine($"      <HintPath>{customS1ApiPath}</HintPath>");
                sb.AppendLine("      <Private>false</Private>");
                sb.AppendLine("    </Reference>");
            }
            else
            {
                sb.AppendLine("    <PackageReference Include=\"S1API.Forked\" Version=\"3.2.0\" />");
            }
            sb.AppendLine("  </ItemGroup>");
            sb.AppendLine("  <ItemGroup Condition=\"'$(Configuration)'=='Il2cpp'\">");
            sb.AppendLine("    <PackageReference Include=\"S1API.Forked\" Version=\"3.2.0\" />");
            sb.AppendLine("    <PackageReference Include=\"Newtonsoft.Json\" Version=\"13.0.4\" />");
            sb.AppendLine("  </ItemGroup>");
            sb.AppendLine();
            sb.AppendLine("  <!-- Each configuration resolves these names from its own assembly folder. -->");
            sb.AppendLine("  <ItemGroup Condition=\"'$(Configuration)'=='CrossCompat' or '$(Configuration)'=='Il2cpp'\">");
            sb.AppendLine("    <Reference Include=\"Newtonsoft.Json\" Condition=\"'$(Configuration)'=='CrossCompat'\">");
            sb.AppendLine("      <HintPath>$(ManagedPath)\\Newtonsoft.Json.dll</HintPath>");
            sb.AppendLine("    </Reference>");
            sb.AppendLine("    <Reference Include=\"Unity.TextMeshPro\">");
            sb.AppendLine("      <HintPath>$(ManagedPath)\\Unity.TextMeshPro.dll</HintPath>");
            sb.AppendLine("    </Reference>");
            sb.AppendLine("    <Reference Include=\"UnityEngine.AssetBundleModule\">");
            sb.AppendLine("      <HintPath>$(ManagedPath)\\UnityEngine.AssetBundleModule.dll</HintPath>");
            sb.AppendLine("    </Reference>");
            sb.AppendLine("    <Reference Include=\"UnityEngine.CoreModule\">");
            sb.AppendLine("      <HintPath>$(ManagedPath)\\UnityEngine.CoreModule.dll</HintPath>");
            sb.AppendLine("    </Reference>");
            sb.AppendLine("    <Reference Include=\"UnityEngine\">");
            sb.AppendLine("      <HintPath>$(ManagedPath)\\UnityEngine.dll</HintPath>");
            sb.AppendLine("    </Reference>");
            sb.AppendLine("    <Reference Include=\"UnityEngine.JSONSerializeModule\">");
            sb.AppendLine("      <HintPath>$(ManagedPath)\\UnityEngine.JSONSerializeModule.dll</HintPath>");
            sb.AppendLine("    </Reference>");
            sb.AppendLine("    <Reference Include=\"UnityEngine.TextRenderingModule\">");
            sb.AppendLine("      <HintPath>$(ManagedPath)\\UnityEngine.TextRenderingModule.dll</HintPath>");
            sb.AppendLine("    </Reference>");
            sb.AppendLine("    <Reference Include=\"UnityEngine.UI\">");
            sb.AppendLine("      <HintPath>$(ManagedPath)\\UnityEngine.UI.dll</HintPath>");
            sb.AppendLine("    </Reference>");
            sb.AppendLine("    <Reference Include=\"UnityEngine.UIElementsModule\">");
            sb.AppendLine("      <HintPath>$(ManagedPath)\\UnityEngine.UIElementsModule.dll</HintPath>");
            sb.AppendLine("    </Reference>");
            sb.AppendLine("    <Reference Include=\"UnityEngine.UIModule\">");
            sb.AppendLine("      <HintPath>$(ManagedPath)\\UnityEngine.UIModule.dll</HintPath>");
            sb.AppendLine("    </Reference>");
            sb.AppendLine("    <Reference Include=\"MelonLoader\">");
            sb.AppendLine("      <HintPath>$(MelonLoaderPath)\\MelonLoader.dll</HintPath>");
            sb.AppendLine("    </Reference>");
            sb.AppendLine("    <Reference Include=\"0Harmony\">");
            sb.AppendLine("      <HintPath>$(MelonLoaderPath)\\0Harmony.dll</HintPath>");
            sb.AppendLine("    </Reference>");
            if (includePhoneApps)
            {
                sb.AppendLine("    <Reference Include=\"Assembly-CSharp\" Condition=\"'$(Configuration)'=='CrossCompat'\">");
                sb.AppendLine("      <HintPath>$(ManagedPath)\\Assembly-CSharp.dll</HintPath>");
                sb.AppendLine("    </Reference>");
            }
            sb.AppendLine("  </ItemGroup>");
            sb.AppendLine("  <ItemGroup Condition=\"'$(Configuration)'=='Il2cpp'\">");
            sb.AppendLine("    <Reference Include=\"Assembly-CSharp\"><HintPath>$(ManagedPath)\\Assembly-CSharp.dll</HintPath></Reference>");
            sb.AppendLine("    <Reference Include=\"Il2Cppmscorlib\"><HintPath>$(ManagedPath)\\Il2Cppmscorlib.dll</HintPath></Reference>");
            sb.AppendLine("    <Reference Include=\"Il2CppInterop.Runtime\"><HintPath>$(MelonLoaderPath)\\Il2CppInterop.Runtime.dll</HintPath></Reference>");
            sb.AppendLine("  </ItemGroup>");
            sb.AppendLine();
            sb.AppendLine("  <ItemGroup>");
            sb.AppendLine("    <Compile Include=\"Core.cs\" />");
            sb.AppendLine("    <Compile Include=\"Utils\\Constants.cs\" />");
            sb.AppendLine("    <Compile Include=\"Quests\\*.cs\" />");
            sb.AppendLine("    <Compile Include=\"NPCs\\*.cs\" />");
            sb.AppendLine("    <Compile Include=\"Items\\*.cs\" />");
            if (includePhoneCalls)
            {
                sb.AppendLine("    <Compile Include=\"PhoneCalls\\*.cs\" />");
            }
            if (includePhoneApps)
            {
                sb.AppendLine("    <Compile Include=\"PhoneApps\\*.cs\" />");
            }
            sb.AppendLine("  </ItemGroup>");
            if (resources != null && resources.Any())
            {
                sb.AppendLine();
                sb.AppendLine("  <ItemGroup>");
                foreach (var resource in resources)
                {
                    var relative = (resource.RelativePath ?? string.Empty).Replace('/', '\\');
                    if (string.IsNullOrWhiteSpace(relative))
                        continue;
                    sb.AppendLine($"    <EmbeddedResource Include=\"{relative}\" />");
                }
                sb.AppendLine("  </ItemGroup>");
            }
            if (includeGlbModels)
            {
                sb.AppendLine("  <PropertyGroup>");
                sb.AppendLine("    <S1MapiAssemblyName Condition=\"'$(Configuration)' == 'Il2cpp'\">S1MAPI_Il2cpp</S1MapiAssemblyName>");
                sb.AppendLine("    <S1MapiAssemblyName Condition=\"'$(S1MapiAssemblyName)' == ''\">S1MAPI_Mono</S1MapiAssemblyName>");
                sb.AppendLine("    <S1MapiPath Condition=\"'$(S1MapiPath)' == '' and Exists('$(ManagedPath)\\..\\..\\UserLibs\\$(S1MapiAssemblyName).dll')\">$(ManagedPath)\\..\\..\\UserLibs\\$(S1MapiAssemblyName).dll</S1MapiPath>");
                sb.AppendLine("    <S1MapiPath Condition=\"'$(S1MapiPath)' == ''\">$(GamePath)\\UserLibs\\$(S1MapiAssemblyName).dll</S1MapiPath>");
                sb.AppendLine("  </PropertyGroup>");
                sb.AppendLine("  <ItemGroup>");
                sb.AppendLine("    <Reference Include=\"$(S1MapiAssemblyName)\"><HintPath>$(S1MapiPath)</HintPath><Private>true</Private></Reference>");
                sb.AppendLine("  </ItemGroup>");
                sb.AppendLine("  <Target Name=\"ValidateGlbDependency\" BeforeTargets=\"ResolveAssemblyReferences\">");
                sb.AppendLine("    <Error Condition=\"!Exists('$(S1MapiPath)')\" Text=\"GLB models require $(S1MapiAssemblyName).dll. Install S1MAPI 2.0.1 or a compatible newer version in the game's UserLibs folder, or set S1MapiPath to the matching runtime DLL.\" />");
                sb.AppendLine("  </Target>");
                var dependencyReadme = Path.Combine(modPath, "GLB-DEPENDENCY.md");
                File.WriteAllText(dependencyReadme, "GLB models require S1MAPI 2.0.1 or a compatible newer version.\n\nInstall S1MAPI_Mono.dll for Mono or S1MAPI_Il2cpp.dll for IL2CPP in the game's UserLibs folder. The generated project first checks UserLibs beside the selected runtime assemblies, then $(GamePath)/UserLibs; advanced builds may override S1MapiPath. The matching dependency is also copied to the build output. Distribute the mod DLL for Mods and the MAPI DLL for UserLibs, with MAPI's license and attribution. Do not distribute Unity or game assemblies.\n\nSource and releases: https://github.com/ifBars/S1MAPI\n");
                result.GeneratedFiles.Add(dependencyReadme);
            }
            sb.AppendLine("</Project>");

            File.WriteAllText(csprojPath, sb.ToString());
            result.GeneratedFiles.Add(csprojPath);
        }

        private void GenerateSolutionFile(string modPath, string modName, ModProjectGenerationResult result)
        {
            var slnPath = Path.Combine(modPath, $"{modName}.sln");
            var sb = new StringBuilder();

            var projectGuid = Guid.NewGuid().ToString("B").ToUpperInvariant();
            var solutionGuid = Guid.NewGuid().ToString("B").ToUpperInvariant();

            sb.AppendLine("Microsoft Visual Studio Solution File, Format Version 12.00");
            sb.AppendLine("# Visual Studio Version 17");
            sb.AppendLine("VisualStudioVersion = 17.0.31903.59");
            sb.AppendLine("MinimumVisualStudioVersion = 10.0.40219.1");
            sb.AppendLine($"Project(\"{{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}}\") = \"{modName}\", \"{modName}.csproj\", \"{projectGuid}\"");
            sb.AppendLine("EndProject");
            sb.AppendLine("Global");
            sb.AppendLine("    GlobalSection(SolutionConfigurationPlatforms) = preSolution");
            sb.AppendLine("        CrossCompat|Any CPU = CrossCompat|Any CPU");
            sb.AppendLine("        Il2cpp|Any CPU = Il2cpp|Any CPU");
            sb.AppendLine("    EndGlobalSection");
            sb.AppendLine("    GlobalSection(ProjectConfigurationPlatforms) = postSolution");
            sb.AppendLine($"        {projectGuid}.CrossCompat|Any CPU.ActiveCfg = CrossCompat|Any CPU");
            sb.AppendLine($"        {projectGuid}.CrossCompat|Any CPU.Build.0 = CrossCompat|Any CPU");
            sb.AppendLine($"        {projectGuid}.Il2cpp|Any CPU.ActiveCfg = Il2cpp|Any CPU");
            sb.AppendLine($"        {projectGuid}.Il2cpp|Any CPU.Build.0 = Il2cpp|Any CPU");
            sb.AppendLine("    EndGlobalSection");
            sb.AppendLine($"    GlobalSection(SolutionProperties) = preSolution");
            sb.AppendLine("        HideSolutionNode = FALSE");
            sb.AppendLine("    EndGlobalSection");
            sb.AppendLine($"    GlobalSection(ExtensibilityGlobals) = postSolution");
            sb.AppendLine($"        SolutionGuid = {solutionGuid}");
            sb.AppendLine("    EndGlobalSection");
            sb.AppendLine("EndGlobal");

            File.WriteAllText(slnPath, sb.ToString());
            result.GeneratedFiles.Add(slnPath);
        }

        private void GenerateConstantsFile(string modPath, string rootNamespace, string modAuthor, string modVersion, string gameStudio, string gameName, ModProjectGenerationResult result)
        {
            var constantsPath = Path.Combine(modPath, "Utils", "Constants.cs");
            var sb = new StringBuilder();

            // Extract mod name from root namespace (last part)
            var modName = rootNamespace.Contains('.') ? rootNamespace.Substring(rootNamespace.LastIndexOf('.') + 1) : rootNamespace;

            sb.AppendLine($"namespace {rootNamespace}.Utils");
            sb.AppendLine("{");
            sb.AppendLine("    public static class Constants");
            sb.AppendLine("    {");
            sb.AppendLine("        /// <summary>");
            sb.AppendLine("        /// Mod information");
            sb.AppendLine("        /// </summary>");
            sb.AppendLine($"        public const string MOD_NAME = \"{EscapeString(modName)}\";");
            sb.AppendLine($"        public const string MOD_VERSION = \"{EscapeString(modVersion)}\";");
            var authorWithTool = string.IsNullOrWhiteSpace(modAuthor) 
                ? "S1 Mod Creator" 
                : $"{modAuthor} & S1 Mod Creator";
            sb.AppendLine($"        public const string MOD_AUTHOR = \"{EscapeString(authorWithTool)}\";");
            sb.AppendLine("        public const string MOD_DESCRIPTION = \"Generated mod\";");
            sb.AppendLine();
            sb.AppendLine("        /// <summary>");
            sb.AppendLine("        /// MelonPreferences configuration");
            sb.AppendLine("        /// </summary>");
            sb.AppendLine($"        public const string PREFERENCES_CATEGORY = \"{modName}\";");
            sb.AppendLine();
            sb.AppendLine("        /// <summary>");
            sb.AppendLine("        /// Game-related constants");
            sb.AppendLine("        /// </summary>");
            sb.AppendLine("        public static class Game");
            sb.AppendLine("        {");
            sb.AppendLine($"            public const string GAME_STUDIO = \"{EscapeString(gameStudio)}\";");
            sb.AppendLine($"            public const string GAME_NAME = \"{EscapeString(gameName)}\";");
            sb.AppendLine("        }");
            sb.AppendLine("    }");
            sb.AppendLine("}");

            File.WriteAllText(constantsPath, sb.ToString());
            result.GeneratedFiles.Add(constantsPath);
        }

        private void GenerateCoreFile(string modPath, string modName, string rootNamespace, QuestProject project, ModProjectGenerationResult result)
        {
            var corePath = Path.Combine(modPath, "Core.cs");
            var sb = new StringBuilder();
            var phoneCalls = project.PhoneCalls ?? Enumerable.Empty<PhoneCallBlueprint>();
            var hasQuests = project.Quests != null && project.Quests.Any();
            var hasItems = project.Items != null && project.Items.Any();
            var hasWeedDrugs = project.Items != null && project.Items.Any(item => item.ItemType == ItemKindOption.WeedDrug);
            var hasCustomDrugs = project.Items != null && project.Items.Any(item => item.ItemType == ItemKindOption.CustomDrug);
            var hasStandardItems = project.Items != null && project.Items.Any(item => item.ItemType != ItemKindOption.WeedDrug && item.ItemType != ItemKindOption.CustomDrug);
            var hasPhoneCalls = phoneCalls.Any();
            var hasPlayerSpawnPhoneCalls = phoneCalls.Any(call => call.QueueMode == PhoneCallQueueMode.OnLocalPlayerSpawned);
            var hasMainScenePhoneCalls = phoneCalls.Any(call => call.QueueMode == PhoneCallQueueMode.OnMainSceneLoaded);
            sb.AppendLine("using System;");
            sb.AppendLine("using System.Collections;");
            sb.AppendLine("using System.Collections.Generic;");
            sb.AppendLine("using System.Linq;");
            sb.AppendLine("using System.Reflection;");
            sb.AppendLine("using MelonLoader;");
            if (hasQuests || hasPhoneCalls)
            {
                sb.AppendLine("using S1API.Quests;");
                sb.AppendLine("using S1API.Quests.Constants;");
            }
            if (hasPhoneCalls)
            {
                sb.AppendLine("using S1API.PhoneCalls;");
            }
            if (hasItems)
            {
                sb.AppendLine("using S1API.Items;");
            }
            if (hasWeedDrugs || hasCustomDrugs)
            {
                sb.AppendLine("using S1API.Lifecycle;");
            }
            sb.AppendLine("using S1API.Entities;");
            sb.AppendLine("using S1API.GameTime;");
            if (hasPhoneCalls)
            {
                sb.AppendLine("using UnityEngine;");
            }
            sb.AppendLine($"using {rootNamespace}.Utils;");
            if (hasQuests)
            {
                sb.AppendLine($"using {rootNamespace}.Quests;");
            }
            if (hasItems)
            {
                sb.AppendLine($"using {rootNamespace}.Items;");
            }
            if (hasPhoneCalls)
            {
                sb.AppendLine($"using {rootNamespace}.PhoneCalls;");
            }
            sb.AppendLine();
            sb.AppendLine($"[assembly: MelonInfo(typeof({rootNamespace}.Core), Constants.MOD_NAME, Constants.MOD_VERSION, Constants.MOD_AUTHOR)]");
            sb.AppendLine("[assembly: MelonGame(Constants.Game.GAME_STUDIO, Constants.Game.GAME_NAME)]");
            sb.AppendLine();
            sb.AppendLine($"namespace {rootNamespace}");
            sb.AppendLine("{");
            sb.AppendLine("    public class Core : MelonMod");
            sb.AppendLine("    {");
            sb.AppendLine("        public static Core? Instance { get; private set; }");
            sb.AppendLine();

            if (hasQuests || hasPhoneCalls)
            {
                sb.AppendLine("        private readonly Dictionary<string, Quest> _registeredQuests = new Dictionary<string, Quest>();");
                if (hasQuests)
                {
                    sb.AppendLine("        private bool _questsRegistered;");
                }
                sb.AppendLine();
            }

            if (hasPhoneCalls)
            {
                sb.AppendLine("        private bool _mainScenePhoneCallsQueued;");
                sb.AppendLine("        private bool _playerSpawnPhoneCallsQueued;");
                sb.AppendLine();
            }

            sb.AppendLine("        public override void OnLateInitializeMelon()");
            sb.AppendLine("        {");
            sb.AppendLine("            Instance = this;");
            if (hasWeedDrugs)
            {
                sb.AppendLine("            GameLifecycle.OnLoadComplete += RegisterWeedDrugs;");
            }
            if (hasCustomDrugs)
            {
                foreach (var item in (project.Items ?? Enumerable.Empty<ItemBlueprint>()).Where(item => item.ItemType == ItemKindOption.CustomDrug))
                {
                    var className = MakeSafeIdentifier(item.ClassName, "GeneratedItem");
                    sb.AppendLine($"            {className}.RegisterProvider();");
                }
                sb.AppendLine("            GameLifecycle.OnPreLoad += RegisterCustomDrugs;");
                sb.AppendLine("            GameLifecycle.OnLoadComplete += DiscoverCustomDrugs;");
            }
            if (hasQuests || hasPlayerSpawnPhoneCalls)
            {
                sb.AppendLine("            Player.LocalPlayerSpawned += HandleLocalPlayerSpawned;");
            }
            sb.AppendLine("        }");
            sb.AppendLine();

            if (hasStandardItems)
            {
                sb.AppendLine("        private void RegisterItems()");
                sb.AppendLine("        {");
                foreach (var item in (project.Items ?? Enumerable.Empty<ItemBlueprint>()).Where(item => item.ItemType != ItemKindOption.WeedDrug && item.ItemType != ItemKindOption.CustomDrug))
                {
                    var className = MakeSafeIdentifier(item.ClassName, "GeneratedItem");
                    sb.AppendLine("            try");
                    sb.AppendLine("            {");
                    sb.AppendLine($"                {className}.Register();");
                    sb.AppendLine("            }");
                    sb.AppendLine("            catch (Exception ex)");
                    sb.AppendLine("            {");
                    sb.AppendLine($"                MelonLogger.Error($\"Failed to register item {className}: {{ex.Message}}\");");
                    sb.AppendLine("            }");
                    sb.AppendLine();
                }
                sb.AppendLine("        }");
                sb.AppendLine();
            }

            if (hasWeedDrugs)
            {
                sb.AppendLine("        private void RegisterWeedDrugs()");
                sb.AppendLine("        {");
                foreach (var item in (project.Items ?? Enumerable.Empty<ItemBlueprint>()).Where(item => item.ItemType == ItemKindOption.WeedDrug))
                {
                    var className = MakeSafeIdentifier(item.ClassName, "GeneratedItem");
                    sb.AppendLine("            try");
                    sb.AppendLine("            {");
                    sb.AppendLine($"                {className}.Register();");
                    sb.AppendLine("            }");
                    sb.AppendLine("            catch (Exception ex)");
                    sb.AppendLine("            {");
                    sb.AppendLine($"                MelonLogger.Error($\"Failed to register weed drug {className}: {{ex.Message}}\");");
                    sb.AppendLine("            }");
                }
                sb.AppendLine("        }");
                sb.AppendLine();
            }

            if (hasCustomDrugs)
            {
                sb.AppendLine("        private void RegisterCustomDrugs()");
                sb.AppendLine("        {");
                foreach (var item in (project.Items ?? Enumerable.Empty<ItemBlueprint>()).Where(item => item.ItemType == ItemKindOption.CustomDrug))
                {
                    var className = MakeSafeIdentifier(item.ClassName, "GeneratedItem");
                    sb.AppendLine("            try");
                    sb.AppendLine("            {");
                    sb.AppendLine($"                {className}.Register();");
                    sb.AppendLine("            }");
                    sb.AppendLine("            catch (Exception ex)");
                    sb.AppendLine("            {");
                    sb.AppendLine($"                MelonLogger.Error($\"Failed to register custom product {className}: {{ex.Message}}\");");
                    sb.AppendLine("            }");
                }
                sb.AppendLine("        }");
                sb.AppendLine();
                sb.AppendLine("        private void DiscoverCustomDrugs()");
                sb.AppendLine("        {");
                foreach (var item in (project.Items ?? Enumerable.Empty<ItemBlueprint>()).Where(item => item.ItemType == ItemKindOption.CustomDrug))
                {
                    var className = MakeSafeIdentifier(item.ClassName, "GeneratedItem");
                    sb.AppendLine("            try");
                    sb.AppendLine("            {");
                    sb.AppendLine($"                {className}.Discover();");
                    sb.AppendLine("            }");
                    sb.AppendLine("            catch (Exception ex)");
                    sb.AppendLine("            {");
                    sb.AppendLine($"                MelonLogger.Error($\"Failed to discover custom product {className}: {{ex.Message}}\");");
                    sb.AppendLine("            }");
                }
                sb.AppendLine("        }");
                sb.AppendLine();
            }

            if (hasItems || hasQuests || hasMainScenePhoneCalls)
            {
                sb.AppendLine("        public override void OnSceneWasInitialized(int buildIndex, string sceneName)");
                sb.AppendLine("        {");
                sb.AppendLine("            if (string.Equals(sceneName, \"Main\", StringComparison.OrdinalIgnoreCase))");
                sb.AppendLine("            {");
                if (hasStandardItems)
                {
                    sb.AppendLine("                RegisterItems();");
                }
                if (hasQuests)
                {
                    sb.AppendLine("                _questsRegistered = false;");
                }
                if (hasPhoneCalls)
                {
                    sb.AppendLine("                _mainScenePhoneCallsQueued = false;");
                    sb.AppendLine("                _playerSpawnPhoneCallsQueued = false;");
                }
                if (hasMainScenePhoneCalls)
                {
                    sb.AppendLine("                MelonCoroutines.Start(QueueMainScenePhoneCalls());");
                }
                sb.AppendLine("            }");
                sb.AppendLine("        }");
                sb.AppendLine();
            }

            if (hasQuests || hasPhoneCalls)
            {
                sb.AppendLine("        public override void OnSceneWasUnloaded(int buildIndex, string sceneName)");
                sb.AppendLine("        {");
                sb.AppendLine("            if (string.Equals(sceneName, \"Main\", StringComparison.OrdinalIgnoreCase))");
                sb.AppendLine("            {");
                if (hasQuests)
                {
                    sb.AppendLine("                _questsRegistered = false;");
                }
                if (hasPhoneCalls)
                {
                    sb.AppendLine("                _mainScenePhoneCallsQueued = false;");
                    sb.AppendLine("                _playerSpawnPhoneCallsQueued = false;");
                }
                sb.AppendLine("            }");
                sb.AppendLine("        }");
                sb.AppendLine();
            }

            if (hasQuests || hasPlayerSpawnPhoneCalls)
            {
                sb.AppendLine("        private void HandleLocalPlayerSpawned(Player player)");
                sb.AppendLine("        {");
                if (hasQuests)
                {
                    sb.AppendLine("            if (!_questsRegistered)");
                    sb.AppendLine("            {");
                    sb.AppendLine("                MelonCoroutines.Start(DelayedQuestRegistration());");
                    sb.AppendLine("            }");
                    if (hasPlayerSpawnPhoneCalls)
                    {
                        sb.AppendLine();
                    }
                }
                if (hasPlayerSpawnPhoneCalls)
                {
                    sb.AppendLine("            if (!_playerSpawnPhoneCallsQueued)");
                    sb.AppendLine("            {");
                    sb.AppendLine("                MelonCoroutines.Start(QueuePlayerSpawnPhoneCalls());");
                    sb.AppendLine("            }");
                }
                sb.AppendLine("        }");
                sb.AppendLine();
            }

            if (hasQuests)
            {
                sb.AppendLine("        private System.Collections.IEnumerator DelayedQuestRegistration()");
                sb.AppendLine("        {");
                sb.AppendLine("            if (_questsRegistered)");
                sb.AppendLine("                yield break;");
                sb.AppendLine();
                sb.AppendLine("            _questsRegistered = true;");
                sb.AppendLine("            // Wait a couple of frames to ensure Unity and S1API finish spawning Player/NPC systems");
                sb.AppendLine("            yield return null;");
                sb.AppendLine("            yield return null;");
                sb.AppendLine("            RegisterQuests();");
                sb.AppendLine("            StartSceneInitQuests();");
                sb.AppendLine("        }");
                sb.AppendLine();
            }

            if (hasMainScenePhoneCalls)
            {
                AppendPhoneCallQueueCoroutine(sb, "QueueMainScenePhoneCalls", "_mainScenePhoneCallsQueued", phoneCalls.Where(call => call.QueueMode == PhoneCallQueueMode.OnMainSceneLoaded));
                sb.AppendLine();
            }

            if (hasPlayerSpawnPhoneCalls)
            {
                AppendPhoneCallQueueCoroutine(sb, "QueuePlayerSpawnPhoneCalls", "_playerSpawnPhoneCallsQueued", phoneCalls.Where(call => call.QueueMode == PhoneCallQueueMode.OnLocalPlayerSpawned), waitTwoFrames: true);
                sb.AppendLine();
            }

            sb.AppendLine("        public override void OnApplicationQuit()");
            sb.AppendLine("        {");
            if (hasQuests || hasPlayerSpawnPhoneCalls)
            {
                sb.AppendLine("            Player.LocalPlayerSpawned -= HandleLocalPlayerSpawned;");
            }
            sb.AppendLine("            Instance = null;");
            sb.AppendLine("        }");
            sb.AppendLine();

            if (hasQuests)
            {
                sb.AppendLine("        private void RegisterQuests()");
                sb.AppendLine("        {");
                sb.AppendLine("            // Access QuestManager.Quests via reflection (it's internal)");
                sb.AppendLine("            var questsField = typeof(QuestManager).GetField(\"Quests\", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);");
                sb.AppendLine("            var questsList = questsField?.GetValue(null) as System.Collections.Generic.List<Quest>;");
                sb.AppendLine();

                // Register all quests
                foreach (var quest in project.Quests ?? Enumerable.Empty<QuestBlueprint>())
                {
                    var className = MakeSafeIdentifier(quest.ClassName, "GeneratedQuest");
                    var questId = string.IsNullOrWhiteSpace(quest.QuestId) ? className : EscapeString(quest.QuestId.Trim());
                    var questKey = MakeSafeIdentifier(quest.ClassName, "quest");

                    sb.AppendLine($"            // Register {className}");
                    sb.AppendLine($"            try");
                    sb.AppendLine("            {");
                    sb.AppendLine("                // Check if quest already exists (loaded from save data)");
                    sb.AppendLine($"                Quest? existingQuest = null;");
                    sb.AppendLine("                if (questsList != null)");
                    sb.AppendLine("                {");
                    sb.AppendLine($"                    existingQuest = questsList.FirstOrDefault(q => q.GetType() == typeof({className}));");
                    sb.AppendLine("                }");
                    sb.AppendLine();
                    sb.AppendLine($"                if (existingQuest != null)");
                    sb.AppendLine("                {");
                    sb.AppendLine("                    // Quest was already loaded from save data, skip creation");
                    sb.AppendLine($"                    _registeredQuests[\"{questId}\"] = existingQuest as {className};");
                    sb.AppendLine("                }");
                    sb.AppendLine("                else");
                    sb.AppendLine("                {");
                    sb.AppendLine("                    // Quest doesn't exist, create it with consistent GUID");
                    sb.AppendLine($"                    var {questKey} = QuestManager.CreateQuest<{className}>(\"{EscapeString(questId)}\") as {className};");
                    sb.AppendLine($"                    if ({questKey} != null)");
                    sb.AppendLine("                    {");
                    sb.AppendLine("                        // Quest initialization happens when Unity calls Start() on the base game quest component");
                    sb.AppendLine("                        // This triggers CreateInternal() via Harmony patch, which calls InitializeQuest() to set up HUD UI");
                    sb.AppendLine("                        // For AutoBegin quests, CreateInternal() will automatically call Begin()");
                    sb.AppendLine($"                        _registeredQuests[\"{questId}\"] = {questKey};");
                    sb.AppendLine("                    }");
                    sb.AppendLine("                }");
                    sb.AppendLine("            }");
                    sb.AppendLine("            catch (Exception ex)");
                    sb.AppendLine("            {");
                    sb.AppendLine($"                MelonLogger.Error($\"Failed to register quest {className}: {{ex.Message}}\");");
                    sb.AppendLine("            }");
                    sb.AppendLine();
                }

                sb.AppendLine("        }");
                sb.AppendLine();
                sb.AppendLine("        private void SubscribeToNPCEvents()");
                sb.AppendLine("        {");
                sb.AppendLine("            // NPC event triggers are handled in individual quest classes via SubscribeToTriggers()");
                sb.AppendLine("            // This prevents duplicate subscriptions and keeps trigger logic with the quest");
                sb.AppendLine("        }");
                sb.AppendLine();
                sb.AppendLine("        private void SubscribeToActionTriggers()");
                sb.AppendLine("        {");
                sb.AppendLine("            // Triggers are handled in individual quest classes via SubscribeToTriggers()");
                sb.AppendLine("            // This prevents duplicate subscriptions and keeps trigger logic with the quest");
                sb.AppendLine("        }");
                sb.AppendLine();
                sb.AppendLine("        private void StartSceneInitQuests()");
                sb.AppendLine("        {");
                sb.AppendLine("            // Note: Quests with AutoBegin = true will automatically begin when CreateInternal() is called");
                sb.AppendLine("            // (which happens when the base game quest's Start() Unity method is invoked).");
                sb.AppendLine("            // We don't need to manually call Begin() here - the AutoBegin property handles it internally in S1API.");

                // Start scene-init quests
                var sceneInitQuests = (project.Quests ?? Enumerable.Empty<QuestBlueprint>()).Where(q => q.StartCondition?.TriggerType == QuestStartTrigger.SceneInit).ToList();
                var autoStartQuests = (project.Quests ?? Enumerable.Empty<QuestBlueprint>()).Where(q => q.StartCondition?.TriggerType == QuestStartTrigger.AutoStart).ToList();

                if (sceneInitQuests.Any() || autoStartQuests.Any())
                {
                    sb.AppendLine("            // Quests with AutoBegin = true will automatically begin when CreateInternal() is called");
                    sb.AppendLine("            // (which happens when the base game quest's Start() Unity method is invoked)");
                    sb.AppendLine("            // No manual Begin() calls needed - AutoBegin handles it internally in S1API");
                    foreach (var quest in sceneInitQuests.Concat(autoStartQuests))
                    {
                        var className = MakeSafeIdentifier(quest.ClassName, "GeneratedQuest");
                        var questKey = EscapeString(quest.QuestId ?? quest.ClassName);

                        sb.AppendLine($"            // {className} will auto-begin if AutoBegin = true");
                        sb.AppendLine($"            // Quest is registered in _registeredQuests[\"{questKey}\"]");
                    }
                }
                else
                {
                    sb.AppendLine("            // No scene-init or auto-start quests configured");
                }

                sb.AppendLine("        }");
            }

            if (hasQuests || hasPhoneCalls)
            {
                sb.AppendLine("        public static Quest? GetRegisteredQuest(string questId)");
                sb.AppendLine("        {");
                sb.AppendLine("            if (Instance == null || string.IsNullOrWhiteSpace(questId))");
                sb.AppendLine("                return null;");
                sb.AppendLine();
                sb.AppendLine("            return Instance._registeredQuests.TryGetValue(questId, out var quest) ? quest : null;");
                sb.AppendLine("        }");
                sb.AppendLine();
            }

            if (hasPhoneCalls)
            {
                AppendPhoneCallFactoryMethods(sb, project);
            }

            sb.AppendLine("    }");
            sb.AppendLine("}");

            File.WriteAllText(corePath, sb.ToString());
            result.GeneratedFiles.Add(corePath);
        }

        private void GenerateQuestFile(string modPath, QuestBlueprint quest, ModProjectGenerationResult result)
        {
            var questCode = _codeGenService.GenerateQuestCode(quest);
            var className = MakeSafeIdentifier(quest.ClassName, "GeneratedQuest");
            var questPath = Path.Combine(modPath, "Quests", $"{className}.cs");

            File.WriteAllText(questPath, questCode);
            result.GeneratedFiles.Add(questPath);
        }

        private void GenerateQuestHookFile(string modPath, QuestBlueprint quest, ModProjectGenerationResult result)
        {
            if (!quest.GenerateHookScaffold)
            {
                return;
            }

            var className = MakeSafeIdentifier(quest.ClassName, "GeneratedQuest");
            var targetNamespace = CodeGeneration.Common.NamespaceNormalizer.Normalize(quest.Namespace);
            var hookPath = Path.Combine(modPath, "Quests", $"{className}.Hooks.cs");
            var sb = new StringBuilder();

            sb.AppendLine("using S1API.Quests;");
            sb.AppendLine();
            sb.AppendLine($"namespace {targetNamespace}");
            sb.AppendLine("{");
            sb.AppendLine($"    public partial class {className}");
            sb.AppendLine("    {");
            sb.AppendLine("        partial void ConfigureGeneratedObjective(int objectiveIndex, QuestEntry entry)");
            sb.AppendLine("        {");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        partial void OnAfterCreatedGenerated()");
            sb.AppendLine("        {");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        partial void OnAfterLoadedGenerated()");
            sb.AppendLine("        {");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        partial void OnAfterTriggerSubscriptionsGenerated()");
            sb.AppendLine("        {");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        partial void OnQuestCompletedGenerated()");
            sb.AppendLine("        {");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        partial void OnQuestFailedGenerated()");
            sb.AppendLine("        {");
            sb.AppendLine("        }");
            sb.AppendLine("    }");
            sb.AppendLine("}");

            if (!File.Exists(hookPath))
            {
                File.WriteAllText(hookPath, sb.ToString());
                result.GeneratedFiles.Add(hookPath);
            }
        }

        private void GenerateNpcFile(string modPath, NpcBlueprint npc, ModProjectGenerationResult result)
        {
            var errors = CodeGeneration.Npc.NpcCodeGenerator.StudioErrors(npc).ToList();
            if (errors.Count > 0)
                throw new InvalidDataException($"{npc.DisplayName} — {string.Join(" ", errors)}");
            var npcCode = _codeGenService.GenerateNpcCode(npc);
            var className = MakeSafeIdentifier(npc.ClassName, "GeneratedNpc");
            var npcPath = Path.Combine(modPath, "NPCs", $"{className}.cs");

            File.WriteAllText(npcPath, npcCode);
            result.GeneratedFiles.Add(npcPath);
        }

        private void GenerateNpcHookFile(string modPath, NpcBlueprint npc, ModProjectGenerationResult result)
        {
            if (!npc.GenerateHookScaffold)
            {
                return;
            }

            var className = MakeSafeIdentifier(npc.ClassName, "GeneratedNpc");
            var targetNamespace = CodeGeneration.Common.NamespaceNormalizer.NormalizeForNpc(npc.Namespace);
            var hookPath = Path.Combine(modPath, "NPCs", $"{className}.Hooks.cs");
            var sb = new StringBuilder();

            sb.AppendLine("using S1API.Entities;");
            sb.AppendLine("using S1API.Messaging;");
            sb.AppendLine();
            sb.AppendLine($"namespace {targetNamespace}");
            sb.AppendLine("{");
            sb.AppendLine($"    public sealed partial class {className}");
            sb.AppendLine("    {");
            sb.AppendLine("        partial void ConfigureGeneratedPrefab(NPCPrefabBuilder builder)");
            sb.AppendLine("        {");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        partial void OnAfterCreatedGenerated()");
            sb.AppendLine("        {");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        partial void OnAfterLoadedGenerated()");
            sb.AppendLine("        {");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        partial void OnResponseLoadedGenerated(Response response)");
            sb.AppendLine("        {");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        partial void OnCustomerUnlockedGenerated()");
            sb.AppendLine("        {");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        partial void OnCustomerDealCompletedGenerated()");
            sb.AppendLine("        {");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        partial void OnCustomerContractAssignedGenerated(float payment, int quantity, int startTime, int endTime)");
            sb.AppendLine("        {");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        partial void OnDealerRecruitedGenerated()");
            sb.AppendLine("        {");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        partial void OnDealerContractAcceptedGenerated()");
            sb.AppendLine("        {");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        partial void OnDealerRecommendedGenerated()");
            sb.AppendLine("        {");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        partial void OnRelationshipChangedGenerated(float relationshipDelta)");
            sb.AppendLine("        {");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        partial void OnRelationshipUnlockedGenerated(NPCRelationship.UnlockType unlockType, bool alreadyUnlocked)");
            sb.AppendLine("        {");
            sb.AppendLine("        }");
            sb.AppendLine("    }");
            sb.AppendLine("}");

            if (!File.Exists(hookPath))
            {
                File.WriteAllText(hookPath, sb.ToString());
                result.GeneratedFiles.Add(hookPath);
            }
        }

        private void GenerateItemFile(string modPath, ItemBlueprint item, ModProjectGenerationResult result)
        {
            var itemCode = _codeGenService.GenerateItemCode(item);
            var className = MakeSafeIdentifier(item.ClassName, "GeneratedItem");
            var itemPath = Path.Combine(modPath, "Items", $"{className}.cs");

            File.WriteAllText(itemPath, itemCode);
            result.GeneratedFiles.Add(itemPath);
        }

        private void GenerateItemHookFile(string modPath, ItemBlueprint item, ModProjectGenerationResult result)
        {
            if (!item.GenerateHookScaffold || item.ItemType == ItemKindOption.WeedDrug || item.ItemType == ItemKindOption.CustomDrug)
            {
                return;
            }

            var className = MakeSafeIdentifier(item.ClassName, "GeneratedItem");
            var targetNamespace = CodeGeneration.Common.NamespaceNormalizer.NormalizeForItem(item.Namespace);
            var hookPath = Path.Combine(modPath, "Items", $"{className}.Hooks.cs");
            var sb = new StringBuilder();

            sb.AppendLine("using S1API.Items;");
            sb.AppendLine("using StorableItemDefinition = S1API.Items.Storable.StorableItemDefinition;");
            sb.AppendLine();
            sb.AppendLine($"namespace {targetNamespace}");
            sb.AppendLine("{");
            sb.AppendLine($"    public static partial class {className}");
            sb.AppendLine("    {");
            sb.AppendLine("        static partial void ConfigureDefinition(StorableItemDefinition definition)");
            sb.AppendLine("        {");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        static partial void ConfigureEquippableBuilder(EquippableBuilder equippableBuilder)");
            sb.AppendLine("        {");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        static partial void OnAfterRegister(StorableItemDefinition definition)");
            sb.AppendLine("        {");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        static partial void OnUse(ItemInstance itemInstance)");
            sb.AppendLine("        {");
            sb.AppendLine("        }");
            sb.AppendLine("    }");
            sb.AppendLine("}");

            if (!File.Exists(hookPath))
            {
                File.WriteAllText(hookPath, sb.ToString());
                result.GeneratedFiles.Add(hookPath);
            }
        }

        private void GeneratePhoneCallFile(string modPath, PhoneCallBlueprint phoneCall, ModProjectGenerationResult result)
        {
            var phoneCallCode = _codeGenService.GeneratePhoneCallCode(phoneCall);
            var className = MakeSafeIdentifier(phoneCall.ClassName, "GeneratedPhoneCall");
            var phoneCallPath = Path.Combine(modPath, "PhoneCalls", $"{className}.cs");

            File.WriteAllText(phoneCallPath, phoneCallCode);
            result.GeneratedFiles.Add(phoneCallPath);
        }

        private void GeneratePhoneCallHookFile(string modPath, PhoneCallBlueprint phoneCall, ModProjectGenerationResult result)
        {
            if (!phoneCall.GenerateHookScaffold)
            {
                return;
            }

            var className = MakeSafeIdentifier(phoneCall.ClassName, "GeneratedPhoneCall");
            var targetNamespace = CodeGeneration.Common.NamespaceNormalizer.NormalizeForPhoneCall(phoneCall.Namespace);
            var hookPath = Path.Combine(modPath, "PhoneCalls", $"{className}.Hooks.cs");
            var sb = new StringBuilder();

            sb.AppendLine("using S1API.Conditions;");
            sb.AppendLine("using S1API.PhoneCalls;");
            sb.AppendLine();
            sb.AppendLine($"namespace {targetNamespace}");
            sb.AppendLine("{");
            sb.AppendLine($"    public partial class {className}");
            sb.AppendLine("    {");
            sb.AppendLine("        partial void ConfigureGeneratedCall()");
            sb.AppendLine("        {");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        partial void OnGeneratedStageBuilt(string stageKey, CallStageEntry stage)");
            sb.AppendLine("        {");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        partial void OnGeneratedTriggerBuilt(string stageKey, string triggerPhase, int triggerIndex, SystemTriggerEntry trigger)");
            sb.AppendLine("        {");
            sb.AppendLine("        }");
            sb.AppendLine("    }");
            sb.AppendLine("}");

            if (!File.Exists(hookPath))
            {
                File.WriteAllText(hookPath, sb.ToString());
                result.GeneratedFiles.Add(hookPath);
            }
        }

        private void GeneratePhoneAppFile(string modPath, PhoneAppBlueprint phoneApp, ModProjectGenerationResult result)
        {
            var phoneAppCode = _codeGenService.GeneratePhoneAppCode(phoneApp);
            var className = MakeSafeIdentifier(phoneApp.ClassName, "GeneratedPhoneApp");
            var phoneAppPath = Path.Combine(modPath, "PhoneApps", $"{className}.cs");

            File.WriteAllText(phoneAppPath, phoneAppCode);
            result.GeneratedFiles.Add(phoneAppPath);
        }

        private void GeneratePhoneAppHookFile(string modPath, PhoneAppBlueprint phoneApp, ModProjectGenerationResult result)
        {
            if (!phoneApp.GenerateHookScaffold)
            {
                return;
            }

            var className = MakeSafeIdentifier(phoneApp.ClassName, "GeneratedPhoneApp");
            var targetNamespace = CodeGeneration.Common.NamespaceNormalizer.NormalizeForPhoneApp(phoneApp.Namespace);
            var hookPath = Path.Combine(modPath, "PhoneApps", $"{className}.Hooks.cs");
            var customButtons = CollectPhoneAppButtonNodes(phoneApp.UiNodes);
            var sb = new StringBuilder();

            sb.AppendLine("using S1API.PhoneApp;");
            sb.AppendLine("using S1API.UI;");
            sb.AppendLine("using S1API.Utils;");
            sb.AppendLine("using ScheduleOne.DevUtilities;");
            sb.AppendLine("using UnityEngine;");
            sb.AppendLine();
            sb.AppendLine($"namespace {targetNamespace}");
            sb.AppendLine("{");
            sb.AppendLine($"    public partial class {className}");
            sb.AppendLine("    {");
            sb.AppendLine("        partial void OnAfterCreatedGenerated()");
            sb.AppendLine("        {");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        partial void OnBuildGeneratedUi(GameObject container)");
            sb.AppendLine("        {");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        partial void OnPhoneClosedGenerated()");
            sb.AppendLine("        {");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        partial void OnExitGenerated(ExitAction exit)");
            sb.AppendLine("        {");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        partial void OnPrimaryButtonPressedGenerated()");
            sb.AppendLine("        {");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        partial void OnSecondaryButtonPressedGenerated()");
            sb.AppendLine("        {");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        partial void OnCustomButtonPressedGenerated(string nodeId)");
            sb.AppendLine("        {");
            if (customButtons.Count > 0)
            {
                sb.AppendLine("            switch (nodeId)");
                sb.AppendLine("            {");
                foreach (var button in customButtons)
                {
                    sb.AppendLine($"                case \"{EscapeString(button.NodeId)}\": // {EscapeString(button.ButtonLabel)}");
                    sb.AppendLine("                    break;");
                }
                sb.AppendLine("            }");
            }
            sb.AppendLine("        }");
            sb.AppendLine("    }");
            sb.AppendLine("}");

            if (!File.Exists(hookPath))
            {
                File.WriteAllText(hookPath, sb.ToString());
                result.GeneratedFiles.Add(hookPath);
            }
        }

        private static List<(string NodeId, string ButtonLabel)> CollectPhoneAppButtonNodes(IEnumerable<PhoneAppUiNodeBlueprint> nodes)
        {
            var results = new List<(string NodeId, string ButtonLabel)>();
            CollectPhoneAppButtonNodesRecursive(nodes, results);
            return results;
        }

        private static void CollectPhoneAppButtonNodesRecursive(
            IEnumerable<PhoneAppUiNodeBlueprint> nodes,
            ICollection<(string NodeId, string ButtonLabel)> results)
        {
            foreach (var node in nodes)
            {
                if (node.NodeType == PhoneAppUiNodeType.Button && !string.IsNullOrWhiteSpace(node.Id))
                {
                    var label = string.IsNullOrWhiteSpace(node.Text) ? node.Name : node.Text;
                    results.Add((node.Id, label));
                }

                if (node.Children.Count > 0)
                {
                    CollectPhoneAppButtonNodesRecursive(node.Children, results);
                }
            }
        }

        private static void AppendPhoneCallQueueCoroutine(
            StringBuilder sb,
            string methodName,
            string queuedFlagName,
            IEnumerable<PhoneCallBlueprint> phoneCalls,
            bool waitTwoFrames = false)
        {
            sb.AppendLine($"        private System.Collections.IEnumerator {methodName}()");
            sb.AppendLine("        {");
            sb.AppendLine($"            if ({queuedFlagName})");
            sb.AppendLine("                yield break;");
            sb.AppendLine();
            sb.AppendLine($"            {queuedFlagName} = true;");
            if (waitTwoFrames)
            {
                sb.AppendLine("            yield return null;");
                sb.AppendLine("            yield return null;");
            }
            else
            {
                sb.AppendLine("            yield return null;");
            }
            sb.AppendLine();

            foreach (var phoneCall in phoneCalls)
            {
                var escapedCallId = EscapeString(phoneCall.CallId);
                var delay = Math.Max(0d, phoneCall.QueueDelaySeconds);
                if (delay > 0d)
                {
                    sb.AppendLine($"            yield return new WaitForSeconds({delay.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}f);");
                }
                sb.AppendLine($"            QueueGeneratedPhoneCall(\"{escapedCallId}\");");
            }

            sb.AppendLine("        }");
        }

        private static void AppendPhoneCallFactoryMethods(StringBuilder sb, QuestProject project)
        {
            sb.AppendLine("        public static bool QueueGeneratedPhoneCall(string callId)");
            sb.AppendLine("        {");
            sb.AppendLine("            var call = CreateGeneratedPhoneCall(callId);");
            sb.AppendLine("            if (call == null)");
            sb.AppendLine("                return false;");
            sb.AppendLine();
            sb.AppendLine("            CallManager.QueueCall(call);");
            sb.AppendLine("            return true;");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        public static PhoneCallDefinition? CreateGeneratedPhoneCall(string callId)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (string.IsNullOrWhiteSpace(callId))");
            sb.AppendLine("                return null;");
            sb.AppendLine();
            sb.AppendLine("            return callId switch");
            sb.AppendLine("            {");
            foreach (var phoneCall in project.PhoneCalls)
            {
                var className = MakeSafeIdentifier(phoneCall.ClassName, "GeneratedPhoneCall");
                sb.AppendLine($"                \"{EscapeString(phoneCall.CallId)}\" => new {className}(),");
            }
            sb.AppendLine("                _ => null");
            sb.AppendLine("            };");
            sb.AppendLine("        }");
            sb.AppendLine();
        }

        /// <summary>
        /// Removes old generated C# files that no longer correspond to current NPCs or Quests.
        /// This handles cases where elements were renamed or deleted.
        /// </summary>
        private void CleanupOldGeneratedFiles(string modPath, QuestProject project, ModProjectGenerationResult result)
        {
            try
            {
                // Collect expected file names from current NPCs and Quests
                var expectedNpcFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var expectedQuestFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var expectedItemFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var expectedPhoneCallFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var expectedPhoneAppFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (var npc in project.Npcs)
                {
                    var className = MakeSafeIdentifier(npc.ClassName, "GeneratedNpc");
                    expectedNpcFiles.Add($"{className}.cs");
                    if (npc.GenerateHookScaffold)
                    {
                        expectedNpcFiles.Add($"{className}.Hooks.cs");
                    }
                }

                foreach (var quest in project.Quests)
                {
                    var className = MakeSafeIdentifier(quest.ClassName, "GeneratedQuest");
                    expectedQuestFiles.Add($"{className}.cs");
                    if (quest.GenerateHookScaffold)
                    {
                        expectedQuestFiles.Add($"{className}.Hooks.cs");
                    }
                }

                foreach (var item in project.Items)
                {
                    var className = MakeSafeIdentifier(item.ClassName, "GeneratedItem");
                    expectedItemFiles.Add($"{className}.cs");
                    if (item.GenerateHookScaffold && item.ItemType != ItemKindOption.WeedDrug && item.ItemType != ItemKindOption.CustomDrug)
                    {
                        expectedItemFiles.Add($"{className}.Hooks.cs");
                    }
                }

                foreach (var phoneApp in project.PhoneApps)
                {
                    var className = MakeSafeIdentifier(phoneApp.ClassName, "GeneratedPhoneApp");
                    expectedPhoneAppFiles.Add($"{className}.cs");
                    if (phoneApp.GenerateHookScaffold)
                    {
                        expectedPhoneAppFiles.Add($"{className}.Hooks.cs");
                    }
                }

                foreach (var phoneCall in project.PhoneCalls)
                {
                    var className = MakeSafeIdentifier(phoneCall.ClassName, "GeneratedPhoneCall");
                    expectedPhoneCallFiles.Add($"{className}.cs");
                    if (phoneCall.GenerateHookScaffold)
                    {
                        expectedPhoneCallFiles.Add($"{className}.Hooks.cs");
                    }
                }

                CleanupGeneratedFiles(Path.Combine(modPath, "NPCs"), expectedNpcFiles, "NPC", result);
                CleanupGeneratedFiles(Path.Combine(modPath, "Quests"), expectedQuestFiles, "Quest", result);
                CleanupGeneratedFiles(Path.Combine(modPath, "Items"), expectedItemFiles, "Item", result);
                CleanupGeneratedFiles(Path.Combine(modPath, "PhoneCalls"), expectedPhoneCallFiles, "Phone Call", result);
                CleanupGeneratedFiles(Path.Combine(modPath, "PhoneApps"), expectedPhoneAppFiles, "Phone App", result);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ModProjectGenerator] Error during cleanup of old files: {ex.Message}");
                result.Warnings.Add($"Error cleaning up old generated files: {ex.Message}");
            }
        }

        private static void CleanupGeneratedFiles(string directory, HashSet<string> expectedFiles, string fileCategory, ModProjectGenerationResult result)
        {
            if (!Directory.Exists(directory))
            {
                return;
            }

            foreach (var filePath in Directory.GetFiles(directory, "*.cs"))
            {
                var fileName = Path.GetFileName(filePath);
                if (expectedFiles.Contains(fileName))
                {
                    continue;
                }

                if (RetryingFileOperations.TryDeleteFile(filePath, out var deleteError, maxRetries: 3))
                {
                    Debug.WriteLine($"[ModProjectGenerator] Deleted old {fileCategory} file: {fileName}");
                    result.Warnings.Add($"Removed old {fileCategory} file: {fileName}");
                    continue;
                }

                Debug.WriteLine($"[ModProjectGenerator] Failed to delete old {fileCategory} file '{fileName}': {deleteError}");
                result.Warnings.Add($"Could not remove old {fileCategory} file '{fileName}': {deleteError}");
            }
        }

        private void ValidateAndCopyResources(QuestProject project, string modPath, ModProjectGenerationResult result)
        {
            foreach (var item in project.Items)
            {
                if (!string.IsNullOrWhiteSpace(item.ModelBundleResourcePath) &&
                    !project.Models.Any(model => string.Equals(model.RelativePath, item.ModelBundleResourcePath, StringComparison.OrdinalIgnoreCase)))
                    result.Errors.Add($"Item '{item.ItemName}' selects model bundle '{item.ModelBundleResourcePath}', which is not in the 3D Models library.");
            }
            if (project.Resources.Count == 0 && project.Models.Count == 0)
            {
                Debug.WriteLine("[ModProjectGenerator] No resources to copy");
                return;
            }

            if (string.IsNullOrWhiteSpace(project.FilePath))
            {
                result.Warnings.Add("Project file path is not set. Cannot copy resources.");
                Debug.WriteLine("[ModProjectGenerator] Missing project file path; skipping resource copy");
                return;
            }

            var projectDir = Path.GetDirectoryName(project.FilePath);
            if (string.IsNullOrWhiteSpace(projectDir))
            {
                result.Warnings.Add("Could not determine project directory. Cannot copy resources.");
                Debug.WriteLine("[ModProjectGenerator] Could not determine project directory");
                return;
            }

            // First, validate all resources exist
            var missingResources = new List<string>();
            var validResources = new List<ResourceAsset>();

            foreach (var asset in project.Resources.Cast<ResourceAsset>().Concat(project.Models))
            {
                var relative = asset.RelativePath;
                Debug.WriteLine($"[ModProjectGenerator] Validating resource '{asset.DisplayName}' ({relative ?? "null"})");
                if (string.IsNullOrWhiteSpace(relative))
                {
                    result.Warnings.Add($"Resource '{asset.DisplayName}' has no path specified");
                    continue;
                }

                if (!ResourcePathHelper.ResourceExists(relative, projectDir))
                {
                    var expectedPath = Path.Combine(projectDir, relative.Replace('/', Path.DirectorySeparatorChar));
                    missingResources.Add($"  • {asset.DisplayName} ({relative})\n    Expected at: {expectedPath}");
                    Debug.WriteLine($"[ModProjectGenerator] Missing resource '{relative}' expected at '{expectedPath}'");
                }
                else
                {
                    if (asset is ModelAsset { IsGlb: true })
                    {
                        try { GlbValidationService.ValidateFile(Path.Combine(projectDir, relative)); }
                        catch (Exception ex)
                        {
                            result.Errors.Add($"GLB model '{asset.DisplayName}': {ex.Message}");
                            continue;
                        }
                    }
                    validResources.Add(asset);
                }
            }

            // Report missing resources
            if (missingResources.Count > 0)
            {
                var errorMessage = $"Error copying resource {(missingResources.Count == 1 ? "file" : "files")}. " +
                                 $"The following resource {(missingResources.Count == 1 ? "file" : "files")} could not be found:\n\n" +
                                 string.Join("\n", missingResources) +
                                 "\n\nThese resources will be excluded from the exported mod. " +
                                 "Please ensure all resource files exist in your project's Resources folder before exporting.";

                result.Errors.Add(errorMessage);
            }

            Debug.WriteLine($"[ModProjectGenerator] Copying {validResources.Count} resource(s) into '{modPath}'");
            // Copy valid resources
            foreach (var asset in validResources)
            {
                var relative = asset.RelativePath;
                var source = Path.Combine(projectDir, relative.Replace('/', Path.DirectorySeparatorChar));
                var destination = Path.Combine(modPath, relative.Replace('/', Path.DirectorySeparatorChar));

                var sourceFullPath = Path.GetFullPath(source);
                var destinationFullPath = Path.GetFullPath(destination);

                // When exporting into the same folder the project already lives in (the default flow),
                // the resource already sits at the correct path. Copying it onto itself is unnecessary
                // and was causing the exporter to delete the original PNG before attempting to read it,
                // leaving the preview blank and the export operation complaining about locked files.
                if (string.Equals(sourceFullPath, destinationFullPath, StringComparison.OrdinalIgnoreCase))
                {
                    // Nothing to copy – simply ensure the directory exists and continue.
                    var existingDir = Path.GetDirectoryName(sourceFullPath);
                    if (!string.IsNullOrEmpty(existingDir))
                    {
                        Directory.CreateDirectory(existingDir);
                    }
                    Debug.WriteLine($"[ModProjectGenerator] Skipping copy for '{relative}' (source equals destination '{sourceFullPath}')");
                    continue;
                }

                var destinationDir = Path.GetDirectoryName(destinationFullPath);
                if (!string.IsNullOrEmpty(destinationDir))
                {
                    Directory.CreateDirectory(destinationDir);
                }

                Debug.WriteLine($"[ModProjectGenerator] Copying '{sourceFullPath}' -> '{destinationFullPath}'");
                if (!RetryingFileOperations.TryCopyFile(sourceFullPath, destinationFullPath, out var copyError, maxRetries: 3))
                {
                    Debug.WriteLine($"[ModProjectGenerator] Copy failed for '{relative}': {copyError}");
                    result.Errors.Add($"Failed to copy resource {relative}: {copyError}");
                }
                else
                {
                    result.GeneratedFiles.Add(destinationFullPath);
                }
            }
        }

        private static string TrimElementSuffix(string namespaceValue)
        {
            if (string.IsNullOrWhiteSpace(namespaceValue))
            {
                return "GeneratedMod";
            }

            var suffixes = new[] { ".Quests", ".NPCs", ".Items", ".PhoneCalls", ".PhoneApps" };
            foreach (var suffix in suffixes)
            {
                if (namespaceValue.EndsWith(suffix, StringComparison.Ordinal))
                {
                    return namespaceValue.Substring(0, namespaceValue.Length - suffix.Length);
                }
            }

            return namespaceValue;
        }

        private static string MakeSafeIdentifier(string? candidate, string fallback)
        {
            if (string.IsNullOrWhiteSpace(candidate))
            {
                return fallback;
            }

            var builder = new StringBuilder();
            foreach (var ch in candidate)
            {
                if (builder.Length == 0)
                {
                    if (char.IsLetter(ch) || ch == '_')
                    {
                        builder.Append(ch);
                    }
                    else if (char.IsDigit(ch))
                    {
                        builder.Append('_').Append(ch);
                    }
                }
                else
                {
                    if (char.IsLetterOrDigit(ch) || ch == '_')
                    {
                        builder.Append(ch);
                    }
                    else
                    {
                        builder.Append('_');
                    }
                }
            }

            var result = builder.ToString();
            return string.IsNullOrEmpty(result) ? fallback : result;
        }

        private static string EscapeString(string? input)
        {
            return input?
                .Replace("\\", "\\\\")
                .Replace("\"", "\\\"")
                .Replace("\r", "\\r")
                .Replace("\n", "\\n") ?? string.Empty;
        }
    }

    /// <summary>
    /// Result of mod project generation
    /// </summary>
    public class ModProjectGenerationResult
    {
        public bool Success { get; set; }
        public string? ErrorMessage { get; set; }
        public string? OutputPath { get; set; }
        public List<string> GeneratedFiles { get; } = new List<string>();
        public List<string> Errors { get; } = new List<string>();
        public List<string> Warnings { get; } = new List<string>();
    }
}
