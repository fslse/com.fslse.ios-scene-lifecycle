using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.iOS.Xcode;
using UnityEngine;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

namespace Fslse.IOSSceneLifecycle.Editor
{
    internal sealed class IOSSceneLifecycle : IPostprocessBuildWithReport
    {
        private const int PostProcessOrder = 44;
        private const string SceneDirectory = "Classes/UI/";
        private const string SceneManifestKey = "UIApplicationSceneManifest";
        // Info.plist uses the same iOS platform qualifier on devices and simulators.
        private const string IOSPlatformSuffix = "-iphoneos";
        private const string SceneConfigurationsKey = "UISceneConfigurations";
        private const string ApplicationSceneRole = "UIWindowSceneSessionRoleApplication";

        private static readonly Dictionary<string, string> TemplateVersions = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "2021.3.45f2", "2021.3.45f2" },
            { "2022.3.62f2", "2022.3.62f2" },
            { "2022.3.62f3", "2022.3.62f2" }
        };

        public int callbackOrder => PostProcessOrder;

        public void OnPostprocessBuild(BuildReport report)
        {
            if (report.summary.platform != BuildTarget.iOS
                || (report.summary.options & BuildOptions.BuildScriptsOnly) != 0)
                return;

            string editorVersion = Application.unityVersion;
            if (!TemplateVersions.TryGetValue(editorVersion, out string templateVersion))
            {
                string warning = GetSkippedExportWarning(report.summary.outputPath, editorVersion, PlayerSettings.iOS.targetDevice);
                if (warning != null)
                    Debug.LogWarning(warning);
                return;
            }

            string minimumVersion = PlayerSettings.iOS.targetOSVersionString;
            if (!Version.TryParse(minimumVersion, out var version) || version.Major < 13)
                throw new BuildFailedException($"The iOS UIScene backport requires a minimum iOS version of 13.0 (current: {minimumVersion}).");

            var package = PackageInfo.FindForAssembly(typeof(IOSSceneLifecycle).Assembly);
            Apply(report.summary.outputPath, Path.Combine(package.resolvedPath, "Templates~"), templateVersion,
                PlayerSettings.iOS.targetDevice);
        }

        private static string GetSkippedExportWarning(string buildPath, string editorVersion, iOSTargetDevice target)
        {
            string plistPath = Path.Combine(buildPath, "Info.plist");
            string message = $"The iOS UIScene backport skipped Unity {editorVersion}. Supported editor versions: {string.Join(", ", TemplateVersions.Keys)}.";

            try
            {
                if (File.Exists(plistPath))
                {
                    var plist = new PlistDocument();
                    plist.ReadFromFile(plistPath);
                    foreach (var manifest in GetTargetManifests(plist.root, target))
                    {
                        if (!HasPrimaryScene(plist.root, manifest.Key))
                            return $"{message} Could not verify a delegate or storyboard for the default application scene in {manifest.Key} for target {manifest.Target}. If the app configures scenes in code, verify its scene delegate there.";
                    }
                    return null;
                }
            }
            catch (Exception exception)
            {
                return $"{message} Could not inspect the exported Info.plist for UIScene support: {exception.Message}";
            }

            return $"{message} The exported Info.plist was not found.";
        }

        private static string GetEffectiveManifestKey(PlistElementDict root, string device)
        {
            foreach (string suffix in new[] { IOSPlatformSuffix + device, device, IOSPlatformSuffix })
            {
                if (root.values.ContainsKey(SceneManifestKey + suffix))
                    return SceneManifestKey + suffix;
            }
            return SceneManifestKey;
        }

        private static bool HasPrimaryScene(PlistElementDict root, string key)
        {
            return root.values.TryGetValue(key, out var manifestElement)
                && manifestElement is PlistElementDict manifest
                && manifest.values.TryGetValue(SceneConfigurationsKey, out var configurationsElement)
                && configurationsElement is PlistElementDict configurations
                && configurations.values.TryGetValue(ApplicationSceneRole, out var sessionsElement)
                && sessionsElement is PlistElementArray sessions
                && sessions.values.Count > 0
                && sessions.values[0] is PlistElementDict configuration
                && (HasNonEmptyString(configuration, "UISceneDelegateClassName")
                    || HasNonEmptyString(configuration, "UISceneStoryboardFile"));
        }

        private static bool HasNonEmptyString(PlistElementDict dict, string key)
        {
            return dict.values.TryGetValue(key, out var value) && value is PlistElementString
                && !string.IsNullOrWhiteSpace(value.AsString());
        }

        private static IEnumerable<(string Key, string Target)> GetTargetManifests(
            PlistElementDict root, iOSTargetDevice target)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string device in new[] { "~iphone", "~ipad", "~ipod" })
            {
                if (target == iOSTargetDevice.iPhoneOnly && device == "~ipad"
                    || target == iOSTargetDevice.iPadOnly && device != "~ipad")
                    continue;

                string key = GetEffectiveManifestKey(root, device);
                if (seen.Add(key))
                    yield return (key, IOSPlatformSuffix + device);
            }
        }

        private static void Apply(string buildPath, string templates, string templateVersion, iOSTargetDevice target)
        {
            string plistPath = Path.Combine(buildPath, "Info.plist");
            var plist = new PlistDocument();
            plist.ReadFromFile(plistPath);
            ConfigureTargetManifests(plist.root, target);

            string projectPath = PBXProject.GetPBXProjectPath(buildPath);
            var project = new PBXProject();
            project.ReadFromFile(projectPath);
            string framework = project.GetUnityFrameworkTargetGuid();
            if (string.IsNullOrEmpty(framework))
                throw new BuildFailedException("The iOS UIScene backport requires the UnityFramework Xcode target.");
            bool usesLegacyNotifications = templateVersion == "2021.3.45f2";
            if (usesLegacyNotifications)
                project.AddFrameworkToProject(framework, "UserNotifications.framework", false);
            // Validate the generated sources and templates before writing the export.
            var patchedFiles = new List<(string Path, string Content)>();
            string versionDirectory = Path.Combine(templates, templateVersion);
            PrepareSource("Classes/UnityAppController.h");
            PrepareSource("Classes/UnityAppController.mm");
            PrepareSource("Classes/Unity/DisplayManager.mm");

            void PrepareSource(string relativePath)
            {
                string path = Path.Combine(buildPath, relativePath);
                string original = File.ReadAllText(path);
                string source = original.Replace("\r\n", "\n");
                string patchName = Path.GetFileName(path) + ".patch";
                string patched = ApplyPatch(source, Path.Combine(versionDirectory, patchName));
                if (patched != source)
                    patchedFiles.Add((path, original.Contains("\r\n") ? patched.Replace("\n", "\r\n") : patched));
            }

            var sceneFiles = new List<(string Path, string Content)>();
            foreach (string name in new[] { "UnityScene.h", "UnityScene.mm" })
            {
                string path = SceneDirectory + name;
                string destination = Path.Combine(buildPath, path);
                string baseTemplate = File.ReadAllText(Path.Combine(templates, name)).Replace("\r\n", "\n");
                string content = usesLegacyNotifications && name == "UnityScene.mm"
                    ? ApplyPatch(baseTemplate, Path.Combine(versionDirectory, name + ".patch")) : baseTemplate;
                string existing = File.Exists(destination) ? File.ReadAllText(destination).Replace("\r\n", "\n") : null;
                if (existing != content)
                {
                    // Previous exports used the shared scene template on all three versions.
                    if (existing != null && existing != baseTemplate)
                        throw new BuildFailedException($"Existing scene source differs from the package template: {destination}. Export to a new directory or merge the native integration.");
                    sceneFiles.Add((destination, content));
                }
                string guid = project.FindFileGuidByProjectPath(path);
                if (string.IsNullOrEmpty(guid))
                {
                    guid = project.AddFile(path, path, PBXSourceTree.Source);
                }
                project.AddFileToBuild(framework, guid);
            }

            foreach (var file in patchedFiles)
                File.WriteAllText(file.Path, file.Content);
            foreach (var file in sceneFiles)
                File.WriteAllText(file.Path, file.Content);
            plist.WriteToFile(plistPath);
            project.WriteToFile(projectPath);
        }

        private static void ConfigureTargetManifests(PlistElementDict root, iOSTargetDevice target)
        {
            foreach (var manifest in GetTargetManifests(root, target))
            {
                try
                {
                    ConfigureScene(GetDict(root, manifest.Key));
                }
                catch (BuildFailedException exception)
                {
                    throw new BuildFailedException($"{manifest.Key}: {exception.Message}");
                }
            }
        }

        private static void ConfigureScene(PlistElementDict manifest)
        {
            const string multipleScenesKey = "UIApplicationSupportsMultipleScenes";
            if (manifest.values.TryGetValue(multipleScenesKey, out var multipleScenes)
                && (!(multipleScenes is PlistElementBoolean) || multipleScenes.AsBoolean()))
                throw new BuildFailedException("The iOS UIScene backport supports only a single interactive scene. UIApplicationSupportsMultipleScenes must be false.");

            var configs = GetDict(manifest, SceneConfigurationsKey);
            var sessions = configs.values.TryGetValue(ApplicationSceneRole, out var existing)
                ? existing as PlistElementArray : configs.CreateArray(ApplicationSceneRole);
            if (sessions == null)
                throw new BuildFailedException($"{ApplicationSceneRole} must be an array of scene configurations.");
            if (sessions.values.Count == 0)
                sessions.AddDict();

            var configurationNames = new HashSet<string>(StringComparer.Ordinal);
            for (int index = 0; index < sessions.values.Count; index++)
            {
                string location = $"{ApplicationSceneRole}[{index}]";
                if (!(sessions.values[index] is PlistElementDict session))
                    throw new BuildFailedException($"{location} must be a scene configuration dictionary.");
                if (session.values.ContainsKey("UISceneStoryboardFile"))
                    throw new BuildFailedException($"{location} cannot use a storyboard with the iOS UIScene backport.");

                const string nameKey = "UISceneConfigurationName";
                if (sessions.values.Count == 1 && !session.values.ContainsKey(nameKey))
                    session.SetString(nameKey, "Default Configuration");
                if (!HasNonEmptyString(session, nameKey))
                    throw new BuildFailedException($"{location} requires a non-empty {nameKey}.");
                string name = session[nameKey].AsString();
                if (!configurationNames.Add(name))
                    throw new BuildFailedException($"{location} has duplicate {nameKey} '{name}'.");

                SetPrimarySceneValue(session, "UISceneClassName", "UIWindowScene", location);
                SetPrimarySceneValue(session, "UISceneDelegateClassName", "UnityScene", location);
            }
            manifest.SetBoolean(multipleScenesKey, false);
        }

        private static void SetPrimarySceneValue(PlistElementDict session, string key, string value, string location)
        {
            if (!session.values.TryGetValue(key, out var existing))
                session.SetString(key, value);
            else if (!(existing is PlistElementString) || existing.AsString() != value)
                throw new BuildFailedException($"{location} requires {key} to be {value} for the iOS UIScene backport.");
        }

        private static PlistElementDict GetDict(PlistElementDict parent, string key)
        {
            if (!parent.values.TryGetValue(key, out var value))
                return parent.CreateDict(key);
            return value as PlistElementDict ?? throw new BuildFailedException($"{key} must be a dictionary.");
        }

        // Match unified diff hunks by their surrounding source, allowing unrelated plugin edits.
        private static string ApplyPatch(string source, string patchPath)
        {
            var before = new StringBuilder();
            var after = new StringBuilder();
            string[] lines = File.ReadAllLines(patchPath);
            int index = 2; // Skip the two file headers.
            while (index < lines.Length)
            {
                string header = lines[index++];
                before.Clear();
                after.Clear();
                while (index < lines.Length && !lines[index].StartsWith("@@", StringComparison.Ordinal))
                {
                    string line = lines[index++];
                    // Some diffs omit the leading space on an empty context line.
                    if (line.Length == 0)
                        line = " ";

                    if (line[0] != '+') before.Append(line, 1, line.Length - 1).Append('\n');
                    if (line[0] != '-') after.Append(line, 1, line.Length - 1).Append('\n');
                }

                string oldText = before.ToString();
                string newText = after.ToString();
                string location = $"{Path.GetFileName(patchPath)} {header}";
                int original = FindUniqueMatch(source, oldText, location);
                int patched = FindUniqueMatch(source, newText, location);

                // An insertion at the edge of a hunk can retain the original inside the patched text.
                if (patched >= 0 && (original < 0 || ContainsMatch(patched, newText.Length, original, oldText.Length)))
                    continue;
                if (original < 0)
                    throw new BuildFailedException($"Unity iOS template mismatch in {location}");
                if (patched >= 0 && !ContainsMatch(original, oldText.Length, patched, newText.Length))
                    throw new BuildFailedException($"Ambiguous Unity iOS patch in {location}: both original and patched text exist.");

                source = source.Remove(original, oldText.Length).Insert(original, newText);
            }
            return source;
        }

        private static int FindUniqueMatch(string source, string text, string location)
        {
            int match = -1;
            for (int start = 0; start < source.Length; )
            {
                int offset = source.IndexOf(text, start, StringComparison.Ordinal);
                if (offset < 0)
                    break;

                // Hunk text includes its trailing newline. Match the leading line boundary too.
                if (offset == 0 || source[offset - 1] == '\n')
                {
                    if (match >= 0)
                        throw new BuildFailedException($"Ambiguous Unity iOS patch in {location}: multiple matches.");
                    match = offset;
                }
                start = offset + 1;
            }
            return match;
        }

        private static bool ContainsMatch(int outer, int outerLength, int inner, int innerLength)
        {
            return inner >= outer && inner + innerLength <= outer + outerLength;
        }
    }
}
