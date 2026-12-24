using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace TextToSpeech.Editor
{
    /// <summary>
    /// DialogueLine inspector: the normal fields, then status, diagnostics (no network needed),
    /// Generate / Play buttons, the takes list and the exact request that would be sent.
    /// </summary>
    [CustomEditor(typeof(DialogueLine))]
    public class DialogueLineEditor : UnityEditor.Editor
    {
        static readonly Color k_Green = new(0.35f, 0.75f, 0.4f);
        static readonly Color k_Amber = new(0.95f, 0.7f, 0.25f);
        static readonly Color k_Grey = new(0.6f, 0.6f, 0.6f);

        DialogueLine Line => (DialogueLine)target;

        VisualElement m_Root;
        Label m_Status;
        VisualElement m_Diagnostics;
        Button m_Generate, m_GenerateAndPlay, m_Play, m_Cancel;
        Foldout m_TakesFoldout, m_SavedFoldout;
        VisualElement m_Takes, m_Saved;
        TextField m_Preview;
        string m_StateKey;
        bool m_CanGenerate;

        public override VisualElement CreateInspectorGUI()
        {
            m_Root = new VisualElement();

            m_Root.Add(new PropertyField(serializedObject.FindProperty(nameof(DialogueLine.actor))));

            var markupRow = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, marginTop = 4 } };
            markupRow.Add(new Label("Markup (VOML)") { style = { marginLeft = 3, flexGrow = 1 } });
            var markup = new TextField { multiline = true, bindingPath = nameof(DialogueLine.markup) };
            markup.style.minHeight = 64;
            markup.style.whiteSpace = WhiteSpace.Normal;
            var mono = EditorGUIUtility.Load("Fonts/RobotoMono/RobotoMono-Regular.ttf") as Font;
            if (mono != null) markup.style.unityFontDefinition = FontDefinition.FromFont(mono);
            markupRow.Add(new VomlTagMenu(markup, serializedObject.FindProperty(nameof(DialogueLine.markup))));
            m_Root.Add(markupRow);
            m_Root.Add(markup);

            m_Root.Add(new PropertyField(serializedObject.FindProperty(nameof(DialogueLine.direction))));
            m_Root.Add(new PropertyField(serializedObject.FindProperty(nameof(DialogueLine.currentClip))));

            m_Status = new Label { style = { unityFontStyleAndWeight = FontStyle.Bold, marginTop = 8, marginLeft = 3 } };
            m_Root.Add(m_Status);

            m_Diagnostics = new VisualElement { style = { marginTop = 4 } };
            m_Root.Add(m_Diagnostics);

            var buttons = new VisualElement { style = { flexDirection = FlexDirection.Row, marginTop = 4 } };
            m_Generate = new Button(() => Generate(false)) { text = "Generate" };
            m_GenerateAndPlay = new Button(() => Generate(true)) { text = "Generate & Play" };
            m_Play = new Button(TogglePlay) { text = "Play" };
            m_Cancel = new Button(() => TextToSpeechGenerator.Cancel(Line)) { text = "Cancel" };
            foreach (var b in new[] { m_Generate, m_GenerateAndPlay, m_Play, m_Cancel })
            {
                b.style.flexGrow = 1;
                buttons.Add(b);
            }
            m_Root.Add(buttons);

            m_TakesFoldout = new Foldout { text = "Takes", value = true, style = { marginTop = 6 } };
            m_Takes = new VisualElement();
            m_TakesFoldout.Add(m_Takes);
            m_Root.Add(m_TakesFoldout);

            m_SavedFoldout = new Foldout
            {
                text = "Other clips of this markup", value = true, viewDataKey = "TextToSpeech.DialogueLineEditor.Saved",
                tooltip = "Clips already saved for this markup by this model and voice (other lines' takes and Voice Actor samples), " +
                          "found from the markup embedded in each clip. Using one costs nothing.",
                style = { marginTop = 4 },
            };
            m_Saved = new VisualElement();
            m_SavedFoldout.Add(m_Saved);
            m_Root.Add(m_SavedFoldout);

            var previewFoldout = new Foldout { text = "Request preview", value = false };
            m_Preview = new TextField { multiline = true, isReadOnly = true };
            m_Preview.style.whiteSpace = WhiteSpace.Normal;
            if (mono != null) m_Preview.style.unityFontDefinition = FontDefinition.FromFont(mono);
            previewFoldout.Add(m_Preview);
            previewFoldout.Add(new Button(() => EditorGUIUtility.systemCopyBuffer = m_Preview.value) { text = "Copy" });
            m_Root.Add(previewFoldout);

            m_Root.TrackSerializedObjectValue(serializedObject, _ => Refresh());
            // Also catches edits to the actor asset and key changes, which don't touch this object.
            m_Root.schedule.Execute(Poll).Every(250);
            m_Root.RegisterCallback<AttachToPanelEvent>(_ => TextToSpeechGenerator.StateChanged += OnGeneratorStateChanged);
            m_Root.RegisterCallback<DetachFromPanelEvent>(_ => TextToSpeechGenerator.StateChanged -= OnGeneratorStateChanged);

            // Azure style checks need the voice list; Poll refreshes when it arrives (IsLoaded is in the state key).
            AzureVoiceCatalog.EnsureLoading();

            Refresh();
            return m_Root;
        }

        void OnGeneratorStateChanged(DialogueLine line)
        {
            if (line == Line) Refresh();
        }

        string ComputeStateKey()
        {
            var line = Line;
            var configured = TtsBackendRegistry.Get(line.ResolvedBackend).IsConfigured(out _);
            return string.Join("|", TextToSpeechGenerator.ComputeChangeHash(line), line.takes.Count,
                AssetDatabase.GetAssetPath(line.currentClip), TextToSpeechGenerator.IsRunning(line), configured,
                AzureVoiceCatalog.IsLoaded, ClipLibrary.Version);
        }

        void Poll()
        {
            if (target == null) return;
            if (ComputeStateKey() != m_StateKey) Refresh();
            UpdatePlayButton();
        }

        void Refresh()
        {
            if (target == null || m_Root == null) return;
            var line = Line;
            m_StateKey = ComputeStateKey();
            var running = TextToSpeechGenerator.IsRunning(line);

            // Status badge
            switch (TextToSpeechGenerator.GetStatus(line))
            {
                case TakeStatus.NeverGenerated: SetStatus("● Never generated", k_Grey); break;
                case TakeStatus.UpToDate: SetStatus("● Up to date", k_Green); break;
                default: SetStatus("● Changed since last take", k_Amber); break;
            }
            if (running) SetStatus("● Generating…", k_Amber);

            // Diagnostics: parse errors and translator warnings for the chosen backend, then the last generation's result.
            m_Diagnostics.Clear();
            var diagnostics = new List<VomlDiagnostic>();
            var request = TextToSpeechGenerator.PreviewRequest(line, diagnostics);
            var backend = TtsBackendRegistry.Get(line.ResolvedBackend);
            foreach (var d in diagnostics) m_Diagnostics.Add(HelpBoxFor(d));
            var last = TextToSpeechGenerator.LastOutcome(line);
            if (last != null && !running)
                foreach (var d in last.Diagnostics)
                    if (d.Level == DiagnosticLevel.Error || d.Level == DiagnosticLevel.Info && last.Success)
                        m_Diagnostics.Add(HelpBoxFor(d));

            // Buttons
            var configured = backend.IsConfigured(out var problem);
            var hasErrors = diagnostics.HasErrors();
            m_CanGenerate = !hasErrors && !running && configured;
            var estimate = TextToSpeechGenerator.EstimateCost(request, backend.Id, line.markup, TextToSpeechSettings.Instance);
            var why = running ? "A request is already running." : hasErrors ? "Fix the errors above first." : problem ?? $"Send this line to {backend.DisplayName}.";
            if (estimate != null && !running && !hasErrors) why += $"\n\nEstimated cost {estimate.Label}\n{estimate.breakdown}";
            foreach (var b in new[] { m_Generate, m_GenerateAndPlay })
            {
                b.SetEnabled(m_CanGenerate);
                b.tooltip = why;
            }
            m_Generate.text = running ? "Generating…"
                : estimate != null ? $"Generate ({backend.DisplayName}) · {estimate.Label}"
                : $"Generate ({backend.DisplayName})";
            m_Cancel.style.display = running ? DisplayStyle.Flex : DisplayStyle.None;
            m_GenerateAndPlay.style.display = running ? DisplayStyle.None : DisplayStyle.Flex;
            UpdatePlayButton();

            RebuildTakes(line);
            RebuildSavedClips(line, request);
            m_Preview.SetValueWithoutNotify(request?.Body ?? "(fix the errors above to see the request)");
        }

        void SetStatus(string text, Color color)
        {
            m_Status.text = text;
            m_Status.style.color = color;
        }

        internal static HelpBox HelpBoxFor(VomlDiagnostic d)
        {
            var type = d.Level switch
            {
                DiagnosticLevel.Error => HelpBoxMessageType.Error,
                DiagnosticLevel.Warning => HelpBoxMessageType.Warning,
                _ => HelpBoxMessageType.Info,
            };
            var text = d.Line > 0 ? $"{d.Message} (line {d.Line}, column {d.Column})" : d.Message;
            return new HelpBox(text, type);
        }

        void UpdatePlayButton()
        {
            if (m_Play == null || target == null) return;
            var playingThis = EditorAudioPreview.IsPlaying && EditorAudioPreview.Playing == Line.currentClip && Line.currentClip != null;
            m_Play.text = playingThis ? "Stop" : "Play";
            m_Play.SetEnabled(Line.currentClip != null || EditorAudioPreview.IsPlaying);
        }

        void TogglePlay()
        {
            if (EditorAudioPreview.IsPlaying) EditorAudioPreview.Stop();
            else EditorAudioPreview.Play(Line.currentClip);
            UpdatePlayButton();
        }

        async void Generate(bool play)
        {
            if (!m_CanGenerate) return;
            var line = Line;
            serializedObject.ApplyModifiedProperties();
            var outcome = await TextToSpeechGenerator.GenerateAsync(line);
            if (play && outcome.Success) EditorAudioPreview.Play(line.currentClip);
            if (target != null)
            {
                serializedObject.Update();
                Refresh();
            }
        }

        void RebuildTakes(DialogueLine line)
        {
            m_Takes.Clear();
            m_TakesFoldout.text = $"Takes ({line.takes.Count})";
            if (line.takes.Count == 0)
            {
                m_Takes.Add(new Label("No takes yet.") { style = { color = k_Grey, marginLeft = 3 } });
                return;
            }
            for (var i = line.takes.Count - 1; i >= 0; i--)
            {
                var take = line.takes[i];
                var isCurrent = take.clip != null && take.clip == line.currentClip;
                var stale = take.markupSnapshot != line.markup || take.directionSnapshot != line.direction;

                var row = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, marginBottom = 1 } };
                var name = take.clip != null ? take.clip.name : "(missing clip)";
                var label = new Label($"{(stale ? "⚠ " : "")}{name}  ·  {take.backend}  ·  {take.voice}  ·  {FormatTime(take.createdUtc)}")
                {
                    tooltip = (stale ? "Made from different markup than the current text:\n" : "") + take.markupSnapshot
                        + (string.IsNullOrEmpty(take.directionSnapshot) ? "" : $"\nDirection: {take.directionSnapshot}")
                        + TakeDetails(take),
                    style = { flexGrow = 1, flexShrink = 1, overflow = Overflow.Hidden, unityFontStyleAndWeight = isCurrent ? FontStyle.Bold : FontStyle.Normal },
                };
                var play = new Button(() => EditorAudioPreview.Play(take.clip)) { text = "▶", tooltip = "Play this take" };
                play.SetEnabled(take.clip != null);
                var use = new Button(() => UseTake(take)) { text = isCurrent ? "Current" : "Use this take" };
                use.SetEnabled(!isCurrent && take.clip != null);
                var remove = new Button(() => RemoveTake(take)) { text = "✕", tooltip = "Remove this take" };
                row.Add(label);
                row.Add(play);
                row.Add(use);
                row.Add(remove);
                m_Takes.Add(row);
            }
        }

        /// <summary>
        /// Lists saved clips of the line's markup by the model and voice it would generate with, leaving out clips that
        /// are already takes of this line. Hidden when there are none.
        /// </summary>
        void RebuildSavedClips(DialogueLine line, TtsRequest request)
        {
            m_Saved.Clear();
            var clips = request == null ? new List<SavedClip>()
                : ClipLibrary.Find(TextToSpeechSettings.Instance, line.ResolvedBackend, request.Model, request.Voice, line.markup);
            var taken = new HashSet<string>();
            foreach (var t in line.takes)
                if (t.clip != null) taken.Add(AssetDatabase.GetAssetPath(t.clip));
            clips.RemoveAll(c => taken.Contains(c.Path));

            m_SavedFoldout.style.display = clips.Count > 0 ? DisplayStyle.Flex : DisplayStyle.None;
            m_SavedFoldout.text = $"Other clips of this markup ({clips.Count})";
            foreach (var saved in clips)
            {
                var c = saved;
                var meta = c.Meta;
                var source = meta == null ? System.IO.Path.GetFileNameWithoutExtension(c.Path)
                    : c.IsSample ? $"Sample · {meta.actorName}"
                    : meta.lineName;
                var parts = new List<string> { source };
                if (!string.IsNullOrEmpty(meta?.direction)) parts.Add($"“{meta.direction}”");
                if (meta != null) parts.Add(FormatTime(meta.createdUtc));
                if (meta?.cost != null && meta.cost.IsKnown) parts.Add(CostRecord.FormatUsd(meta.cost.usd));

                var row = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, marginBottom = 1 } };
                row.Add(new Label(string.Join("  ·  ", parts))
                {
                    tooltip = c.Path + (meta == null ? "\n(no embedded metadata)" : "\n" + meta.markup
                        + (string.IsNullOrEmpty(meta.direction) ? "" : $"\nDirection: {meta.direction}")
                        + TakeDetails(TakeFrom(meta, null, line.ResolvedBackend))),
                    style = { flexGrow = 1, flexShrink = 1, overflow = Overflow.Hidden },
                });
                var play = new Button(() => EditorAudioPreview.Play(AssetDatabase.LoadAssetAtPath<AudioClip>(c.Path))) { text = "▶", tooltip = "Play this clip" };
                var use = new Button(() => UseSavedClip(c, request)) { text = "Use this take", tooltip = "Add this clip to the line's takes and make it current. Nothing is sent." };
                row.Add(play);
                row.Add(use);
                m_Saved.Add(row);
            }
        }

        /// <summary>A take record for a saved clip, filled from its embedded metadata.</summary>
        static GeneratedTake TakeFrom(WavMetadata meta, AudioClip clip, TtsBackendId backend)
        {
            var take = new GeneratedTake
            {
                clip = clip,
                backend = backend,
                model = meta?.model,
                voice = meta?.voice,
                markupSnapshot = meta?.markup,
                directionSnapshot = meta?.direction ?? "",
                createdUtc = meta?.createdUtc,
                captions = meta?.captions != null ? new List<CaptionSegment>(meta.captions) : new List<CaptionSegment>(),
            };
            TextToSpeechGenerator.ApplyCost(take, meta?.cost);
            return take;
        }

        /// <summary>
        /// Adopts a saved clip as a take of this line (in date order) and makes it current. It counts as up to date when
        /// it was spoken with the line's direction; the markup matched already, up to whitespace.
        /// </summary>
        void UseSavedClip(SavedClip saved, TtsRequest request)
        {
            var line = Line;
            var clip = AssetDatabase.LoadAssetAtPath<AudioClip>(saved.Path);
            if (clip == null)
            {
                Debug.LogWarning($"Text to Speech: could not load {saved.Path} as an AudioClip.", line);
                return;
            }

            var take = TakeFrom(saved.Meta, clip, line.ResolvedBackend);
            take.model ??= request?.Model;
            take.voice ??= request?.Voice;
            take.markupSnapshot = line.markup;
            if (saved.Meta == null) take.directionSnapshot = line.direction ?? "";
            if ((take.directionSnapshot ?? "") == (line.direction ?? "")) take.changeHash = TextToSpeechGenerator.ComputeChangeHash(line);
            take.createdUtc ??= System.IO.File.GetLastWriteTimeUtc(saved.Path).ToString("o", CultureInfo.InvariantCulture);

            Undo.RecordObject(line, "Use Saved Clip");
            var index = line.takes.Count;
            while (index > 0 && string.CompareOrdinal(line.takes[index - 1].createdUtc, take.createdUtc) > 0) index--;
            line.takes.Insert(index, take);
            line.currentClip = clip;
            EditorUtility.SetDirty(line);
            AssetDatabase.SaveAssetIfDirty(line);
            serializedObject.Update();
            Refresh();
        }

        void UseTake(GeneratedTake take)
        {
            var line = Line;
            Undo.RecordObject(line, "Use Take");
            line.currentClip = take.clip;
            EditorUtility.SetDirty(line);
            AssetDatabase.SaveAssetIfDirty(line);
            serializedObject.Update();
            Refresh();
        }

        /// <summary>
        /// Removes <paramref name="take"/> from the line, optionally moving its clip to the OS trash. If it was the
        /// current take, the newest remaining take with a clip becomes current (or none).
        /// </summary>
        void RemoveTake(GeneratedTake take)
        {
            var line = Line;
            var clipPath = take.clip != null ? AssetDatabase.GetAssetPath(take.clip) : null;
            var sharedClip = take.clip != null && line.takes.Exists(t => t != take && t.clip == take.clip);
            var canDeleteClip = !string.IsNullOrEmpty(clipPath) && !sharedClip;

            bool deleteClip;
            if (canDeleteClip)
            {
                // 0 = Remove & Delete Clip, 1 = Cancel, 2 = Remove, Keep Clip
                var choice = EditorUtility.DisplayDialogComplex("Remove Take",
                    $"Remove this take from '{line.name}'?\n\n{clipPath}\n\nDeleting the clip moves it to the trash; removing the take can be undone, deleting the clip cannot (except from the trash).",
                    "Remove & Delete Clip", "Cancel", "Remove, Keep Clip");
                if (choice == 1) return;
                deleteClip = choice == 0;
            }
            else
            {
                if (!EditorUtility.DisplayDialog("Remove Take", $"Remove this take from '{line.name}'?", "Remove", "Cancel")) return;
                deleteClip = false;
            }

            if (EditorAudioPreview.IsPlaying && EditorAudioPreview.Playing == take.clip) EditorAudioPreview.Stop();

            Undo.RecordObject(line, "Remove Take");
            var wasCurrent = take.clip != null && take.clip == line.currentClip && !sharedClip;
            line.takes.Remove(take);
            if (wasCurrent)
            {
                line.currentClip = null;
                for (var i = line.takes.Count - 1; i >= 0; i--)
                    if (line.takes[i].clip != null) { line.currentClip = line.takes[i].clip; break; }
            }
            EditorUtility.SetDirty(line);
            AssetDatabase.SaveAssetIfDirty(line);

            if (deleteClip && !AssetDatabase.MoveAssetToTrash(clipPath))
                Debug.LogWarning($"Text to Speech: could not move {clipPath} to the trash.", line);

            serializedObject.Update();
            Refresh();
        }

        /// <summary>The take's captions and cost for its tooltip: "\n\nCaptions:\n0.1–2.1 s  Why's it so quiet?\n…\nCost: $0.0011 billed".</summary>
        internal static string TakeDetails(GeneratedTake take)
        {
            var sb = new System.Text.StringBuilder();
            if (take.captions != null && take.captions.Count > 0)
            {
                sb.Append("\n\nCaptions:");
                foreach (var c in take.captions) sb.Append('\n').Append(c);
            }
            if (take.costUsd >= 0)
            {
                sb.Append($"\nCost: {CostRecord.FormatUsd(take.costUsd)} {take.costBasis}");
                if (take.outputTokens > 0) sb.Append($" · {take.outputTokens:N0} audio tokens");
                else if (take.billedCharacters > 0) sb.Append($" · {take.billedCharacters:N0} characters");
            }
            return sb.ToString();
        }

        static string FormatTime(string iso) =>
            DateTime.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t)
                ? t.ToLocalTime().ToString("d MMM HH:mm", CultureInfo.CurrentCulture)
                : iso;
    }
}
