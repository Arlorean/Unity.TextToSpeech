using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace TextToSpeech.Editor
{
    /// <summary>
    /// Draws a generated clip's embedded captions and metadata (its "vomd" chunk) in the AudioClip import Inspector's
    /// header, via the public <see cref="UnityEditor.Editor.finishedDefaultHeaderGUI"/> hook rather than replacing
    /// Unity's own AudioImporter inspector. Clips without the chunk draw nothing.
    /// </summary>
    [InitializeOnLoad]
    static class ClipMetadataHeader
    {
        static GUIStyle s_Caption;

        /// <summary>File reads so far; lets a test check the cache.</summary>
        internal static int Reads => ClipLibrary.Reads;

        /// <summary>Set once the hook has drawn a header, so it can be verified to fire for the import inspector.</summary>
        internal static string LastDrawnPath { get; private set; }

        static ClipMetadataHeader()
        {
            UnityEditor.Editor.finishedDefaultHeaderGUI -= Draw;
            UnityEditor.Editor.finishedDefaultHeaderGUI += Draw;
        }

        /// <summary>The asset path a header's editor is showing, when that is a single .wav file.</summary>
        static string WavPath(UnityEditor.Editor editor)
        {
            if (editor == null || editor.targets == null || editor.targets.Length != 1) return null;
            var path = editor.target is AssetImporter importer ? importer.assetPath : AssetDatabase.GetAssetPath(editor.target);
            return !string.IsNullOrEmpty(path) && path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) ? path : null;
        }

        /// <summary>The clip's embedded metadata, cached by path and last write time; null when it has none.</summary>
        internal static WavMetadata Read(string path) => ClipLibrary.Read(path);

        static void Draw(UnityEditor.Editor editor)
        {
            var path = WavPath(editor);
            if (path == null) return;
            var meta = Read(path);
            if (meta == null) return;
            LastDrawnPath = path;

            s_Caption ??= new GUIStyle(EditorStyles.boldLabel) { wordWrap = true };

            EditorGUILayout.Space(2);
            DrawCaptions(meta);

            EditorGUILayout.LabelField(string.Join(" · ", NonEmpty(meta.model, meta.voice)), EditorStyles.miniLabel);

            using (new EditorGUILayout.HorizontalScope())
            {
                PingButton("Actor", meta.actorName, meta.actorGuid);
                PingButton("Line", meta.lineName, meta.lineGuid);
                GUILayout.FlexibleSpace();
            }

            EditorGUILayout.LabelField(CostLine(meta.cost, meta.createdUtc), EditorStyles.miniLabel);
            EditorGUILayout.Space(2);
        }

        static bool s_ShowSegments = true;

        /// <summary>
        /// The caption in bold, then a "Captions (N)" foldout with one selectable line per segment, so each line can be
        /// copied with Ctrl+C or right-click › Copy.
        /// </summary>
        static void DrawCaptions(WavMetadata meta)
        {
            var caption = meta.CaptionText;
            SelectableText(string.IsNullOrEmpty(caption) ? "(no caption)" : caption, s_Caption);
            if (meta.captions.Count > 1)
            {
                s_ShowSegments = EditorGUILayout.Foldout(s_ShowSegments, $"Captions ({meta.captions.Count})", true);
                if (s_ShowSegments)
                    using (new EditorGUI.IndentLevelScope())
                        foreach (var c in meta.captions)
                            SelectableText(c.ToString(), EditorStyles.wordWrappedMiniLabel);
            }
        }

        /// <summary>One "0.3–1.8 s  Hold position." line per segment.</summary>
        internal static string TimedText(IEnumerable<CaptionSegment> captions) => string.Join("\n", captions);

        /// <summary>Text that can be selected and copied (Ctrl+C), sized to wrap at the inspector's width.</summary>
        static void SelectableText(string text, GUIStyle style)
        {
            var width = EditorGUIUtility.currentViewWidth - 24 - EditorGUI.indentLevel * 15;
            var height = style.CalcHeight(new GUIContent(text), Mathf.Max(60, width));
            EditorGUILayout.SelectableLabel(text, style, GUILayout.Height(height));
        }

        static IEnumerable<string> NonEmpty(params string[] values)
        {
            foreach (var v in values)
                if (!string.IsNullOrEmpty(v)) yield return v;
        }

        static void PingButton(string label, string name, string guid)
        {
            if (string.IsNullOrEmpty(name)) return;
            var path = string.IsNullOrEmpty(guid) ? null : AssetDatabase.GUIDToAssetPath(guid);
            using (new EditorGUI.DisabledScope(string.IsNullOrEmpty(path)))
            {
                var content = new GUIContent($"{label}: {name}", string.IsNullOrEmpty(path) ? "Not in this project." : $"Show {path}");
                if (GUILayout.Button(content, EditorStyles.miniButton, GUILayout.ExpandWidth(false)))
                    EditorGUIUtility.PingObject(AssetDatabase.LoadMainAssetAtPath(path));
            }
        }

        /// <summary>What the clip cost, when it was recorded and how much it used: "$0.00066 billed (2026-11-09) · 108 audio tokens".</summary>
        internal static string CostLine(CostRecord cost, string createdUtc)
        {
            var date = DateTime.TryParse(createdUtc, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind, out var t)
                ? $" ({t.ToLocalTime():yyyy-MM-dd})"
                : "";
            if (cost == null || !cost.IsKnown) return "Cost unknown" + date;
            var parts = new List<string> { cost.Summary + date };
            if (cost.outputTokens > 0) parts.Add($"{cost.outputTokens:N0} audio tokens");
            else if (cost.characters > 0) parts.Add($"{cost.characters:N0} characters");
            return string.Join(" · ", parts);
        }
    }
}
