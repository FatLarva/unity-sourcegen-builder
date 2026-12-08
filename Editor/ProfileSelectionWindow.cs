using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

namespace SourceGenBuilder.Editor
{
    internal sealed class ProfileSelectionWindow : EditorWindow
    {
        // SourceGeneratorProfile.cs.meta is shared with the original Builder package.
        private const string ProfileScriptGuid = "35d9f023c5bb94b42b8a48e12547d0af";
        private const int ProfileHeaderLineCount = 24;
        private const float ProfileStatusWidth = 100;
        private const float AddButtonWidth = 110;

        private SourceGenBuilderSettings _settings;
        private Func<bool> _canApply;
        private Action _onApplied;
        private ProfileResult[] _results;
        private string _search = "";
        private string _applyError;
        private Vector2 _scroll;

        private sealed class ProfileResult
        {
            public ProfileResult(string name, string location, SourceGeneratorProfile profile, string samplePath = null)
            {
                Name = name;
                Location = location;
                Profile = profile;
                SamplePath = samplePath;
            }

            public string Name { get; }
            public string Location { get; }
            public SourceGeneratorProfile Profile { get; set; }
            public string SamplePath { get; }
            public bool IsSelected { get; set; }
            public bool RequiresImport => Profile == null && SamplePath != null;
            public bool IsAvailable => Profile != null || RequiresImport;

            public bool Matches(string query)
            {
                return Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                       Location.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
            }
        }

        public static void Open(SourceGenBuilderSettings settings, Func<bool> canApply, Action onApplied)
        {
            var window = GetWindow<ProfileSelectionWindow>(utility: true, title: "Find Profiles", focus: true);
            window.minSize = new Vector2(440, 280);
            window._canApply = canApply;
            window._onApplied = onApplied;
            if (window._settings == settings && window._results != null)
            {
                return;
            }

            window._settings = settings;
            window._results = FindProfiles(settings)
                .OrderBy(result => result.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(result => result.Location, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            window._search = "";
            window._applyError = null;
            window._scroll = Vector2.zero;
        }

        private void OnGUI()
        {
            if (_settings == null || _results == null)
            {
                Close();
                return;
            }

            EditorGUILayout.LabelField(_settings.name, EditorStyles.boldLabel);
            _search = EditorGUILayout.TextField("Search", _search);

            using (var scroll = new EditorGUILayout.ScrollViewScope(_scroll, GUILayout.ExpandHeight(true)))
            {
                _scroll = scroll.scrollPosition;
                string query = _search.Trim();
                bool hasResults = false;
                foreach (var result in _results)
                {
                    if (result.Matches(query))
                    {
                        DrawResult(result);
                        hasResults = true;
                    }
                }

                if (!hasResults)
                {
                    EditorGUILayout.LabelField("No matching profiles.", EditorStyles.miniLabel);
                }
            }

            if (!string.IsNullOrEmpty(_applyError))
            {
                EditorGUILayout.HelpBox(_applyError, MessageType.Warning);
            }

            bool shouldClose;
            bool shouldAdd;
            int selectedCount = _results.Count(IsPending);
            using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField($"{selectedCount} selected");
                GUILayout.FlexibleSpace();
                shouldClose = GUILayout.Button("Cancel", GUILayout.Width(AddButtonWidth));
                using (new EditorGUI.DisabledScope(selectedCount == 0 || !CanApply()))
                {
                    shouldAdd = GUILayout.Button("Add Selected", GUILayout.Width(AddButtonWidth));
                }
            }

            if (shouldClose)
            {
                Close();
            }
            else if (shouldAdd)
            {
                AddSelected();
            }
        }

        private void DrawResult(ProfileResult result)
        {
            bool alreadyAdded = IsAlreadyAdded(result);
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(alreadyAdded || !result.IsAvailable))
                {
                    bool isChecked = EditorGUILayout.ToggleLeft(result.Name, alreadyAdded || result.IsSelected);
                    if (!alreadyAdded)
                    {
                        result.IsSelected = isChecked;
                    }
                }

                string status = alreadyAdded ? "Already added" : result.RequiresImport ? "Requires import" : "";
                EditorGUILayout.LabelField(status, EditorStyles.miniLabel, GUILayout.Width(ProfileStatusWidth));
            }

            EditorGUILayout.LabelField(new GUIContent(result.Location, result.Location), EditorStyles.miniLabel);
            EditorGUILayout.Space(EditorGUIUtility.standardVerticalSpacing);
        }

        private bool IsAlreadyAdded(ProfileResult result)
        {
            return result.Profile != null && _settings.Profiles.Contains(result.Profile);
        }

        private bool IsPending(ProfileResult result)
        {
            return result.IsSelected && result.IsAvailable && !IsAlreadyAdded(result);
        }

        private bool CanApply()
        {
            return _canApply != null && _canApply() &&
                   AssetDatabase.IsOpenForEdit(_settings, StatusQueryOptions.UseCachedIfPossible);
        }

        private void AddSelected()
        {
            if (!CanApply())
            {
                return;
            }

            var selected = _results.Where(IsPending).ToArray();
            if (selected.Length == 0)
            {
                return;
            }

            int importCount = selected.Count(result => result.RequiresImport);
            if (importCount != 0 && !EditorUtility.DisplayDialog(
                    "Import source generator profiles",
                    $"Add the selected profiles to {_settings.name}?\n\n" +
                    $"Only the {importCount} selected profile asset(s) from Samples~ will be copied into the project.",
                    "Import and Add",
                    "Cancel"))
            {
                return;
            }

            using var serializedSettings = new SerializedObject(_settings);
            var profiles = serializedSettings.FindProperty("_profiles");
            bool importFailed = false;
            foreach (var result in selected)
            {
                if (result.RequiresImport)
                {
                    result.Profile = ImportSampleProfile(result.SamplePath);
                }

                if (result.Profile == null)
                {
                    importFailed = true;
                    continue;
                }

                int newIndex = profiles.arraySize;
                profiles.arraySize++;
                profiles.GetArrayElementAtIndex(newIndex).objectReferenceValue = result.Profile;
                result.IsSelected = false;
            }

            if (serializedSettings.ApplyModifiedProperties())
            {
                _onApplied?.Invoke();
            }

            if (importFailed)
            {
                _applyError = "Some selected profiles could not be imported. See the Console.";
            }
            else
            {
                Close();
            }
        }

        private static IEnumerable<ProfileResult> FindProfiles(SourceGenBuilderSettings settings)
        {
            var visibleProfiles = AssetDatabase.FindAssets("t:SourceGeneratorProfile")
                .Select(AssetDatabase.GUIDToAssetPath)
                .Select(AssetDatabase.LoadAssetAtPath<SourceGeneratorProfile>)
                .Concat(settings.Profiles)
                .Where(profile => profile != null)
                .Distinct()
                .ToArray();

            foreach (var profile in visibleProfiles)
            {
                string name = string.IsNullOrWhiteSpace(profile.DisplayName) ? profile.name : profile.DisplayName;
                yield return new ProfileResult(name, AssetDatabase.GetAssetPath(profile), profile);
            }

            foreach (var package in PackageInfo.GetAllRegisteredPackages())
            {
                string sampleRoot = Path.Combine(package.resolvedPath, "Samples~");
                if (!Directory.Exists(sampleRoot))
                {
                    continue;
                }

                foreach (string path in Directory.EnumerateFiles(sampleRoot, "*.asset", SearchOption.AllDirectories))
                {
                    string name = Path.GetFileNameWithoutExtension(path);
                    if (visibleProfiles.Any(profile => profile.name == name &&
                        PathUtils.Normalize(profile.SourceRoot).StartsWith($"Packages/{package.name}/", StringComparison.Ordinal)))
                    {
                        continue;
                    }

                    if (IsProfileAsset(path))
                    {
                        string relativePath = Path.GetRelativePath(sampleRoot, path).Replace('\\', '/');
                        yield return new ProfileResult(name, $"Packages/{package.name}/Samples~/{relativePath}", null, path);
                    }
                }
            }
        }

        private static bool IsProfileAsset(string path)
        {
            try
            {
                using var reader = File.OpenText(path);
                if (reader.ReadLine() != "%YAML 1.1")
                {
                    return false;
                }

                for (int lineIndex = 0; lineIndex < ProfileHeaderLineCount; lineIndex++)
                {
                    string line = reader.ReadLine();
                    if (line == null)
                    {
                        return false;
                    }

                    if (line.TrimStart().StartsWith("m_Script:", StringComparison.Ordinal))
                    {
                        return line.Contains($"guid: {ProfileScriptGuid},");
                    }
                }
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
            {
                Debug.LogWarning($"Source Gen Builder could not read '{path}': {exception.Message}");
            }

            return false;
        }

        private SourceGeneratorProfile ImportSampleProfile(string sourcePath)
        {
            string settingsPath = AssetDatabase.GetAssetPath(_settings);
            string folder = settingsPath.StartsWith("Assets/", StringComparison.Ordinal)
                ? PathUtils.Normalize(Path.GetDirectoryName(settingsPath))
                : "Assets";
            string assetPath = AssetDatabase.GenerateUniqueAssetPath($"{folder}/{Path.GetFileName(sourcePath)}");
            try
            {
                string destination = Path.Combine(SourceGenBuilderConstants.ProjectRoot, assetPath);
                File.WriteAllBytes(destination, File.ReadAllBytes(sourcePath));
                AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceSynchronousImport);
                return AssetDatabase.LoadAssetAtPath<SourceGeneratorProfile>(assetPath);
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
            {
                Debug.LogError($"Source Gen Builder could not import '{sourcePath}': {exception.Message}");
                return null;
            }
        }
    }
}
