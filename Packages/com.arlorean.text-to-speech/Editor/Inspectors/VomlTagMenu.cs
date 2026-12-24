using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace TextToSpeech.Editor
{
    /// <summary>
    /// A VOML tag that can be inserted into a line. One that applies to words has both an opening and a closing
    /// half and goes around them; one that stands alone, such as a pause, has only <see cref="Open"/>.
    /// </summary>
    /// <remarks>
    /// The list also holds what is not a tag but that Gemini is documented to act on: an ellipsis, a dash, a comma
    /// and words in capitals. See https://ai.google.dev/gemini-api/docs/speech-generation, "Pacing and pauses" and
    /// "Emphasis". Captions show these as typed, which is why each tooltip says so.
    /// </remarks>
    public readonly struct VomlTag
    {
        /// <summary>The words a tag goes around when nothing is selected, left selected to be typed over.</summary>
        public const string Placeholder = "words";

        /// <summary>The tag as typed, or its opening half.</summary>
        public readonly string Open;

        /// <summary>The closing half; empty for a tag that stands alone.</summary>
        public readonly string Close;

        /// <summary>What the tag does, and how the services differ.</summary>
        public readonly string Tooltip;

        /// <summary>The whole tag as the menu lists it, e.g. <c>&lt;emph&gt;…&lt;/emph&gt;</c>.</summary>
        public readonly string Label;

        /// <summary>True for the entry that has no tag at all, and puts the words themselves in capitals.</summary>
        public readonly bool Capitalizes;

        VomlTag(string open, string close, string label, string tooltip, bool capitalizes = false)
        {
            Open = open;
            Close = close;
            Label = label;
            Tooltip = tooltip;
            Capitalizes = capitalizes;
        }

        /// <summary>True for one that applies to words, and keeps the selected ones rather than replacing them.</summary>
        public bool Wraps => Close.Length > 0 || Capitalizes;

        /// <summary>The tags in the order the menu lists them.</summary>
        public static readonly IReadOnlyList<VomlTag> Common = new[]
        {
            Alone("<pause/>", "A medium pause.\nGemini makes it the same as a short one."),
            Alone("<pause len=\"short\"/>", "A short pause."),
            Alone("<pause len=\"long\"/>", "A long pause."),
            Alone("<pause ms=\"500\"/>", "A pause of that many milliseconds, from 1 to 10000.\nGemini only knows two lengths: 700 or more is a long pause, less is a short one."),
            Typed("...", "hesitate", "Trails off or hesitates, for as long as sounds natural."),
            Typed("--", "break off", "Breaks off or changes tack, with a slight hesitation."),
            Typed(",", "slight pause", "The slightest pause."),

            Around("emph", "", "Stresses the words.\nGemini is sent them in CAPITALS."),
            Around("emph", "level=\"strong\"", "Stresses the words strongly.\nGemini makes it the same as <emph>."),
            new VomlTag("", "", "CAPITALS", "Stresses the words." + k_NotATag + "\n<emph> sends Gemini the same thing and leaves the captions alone.", true),

            Around("prosody", "rate=\"slow\"", "Says the words slowly.\nrate can also be x-slow, or a percentage such as 80%."),
            Around("prosody", "rate=\"fast\"", "Says the words quickly.\nrate can also be x-fast, or a percentage such as 120%."),
            Around("prosody", "pitch=\"low\"", "Says the words in a lower voice.\npitch can also be x-low, or a change such as -2st (semitones)."),
            Around("prosody", "pitch=\"high\"", "Says the words in a higher voice.\npitch can also be x-high, or a change such as +2st (semitones)."),
            Around("prosody", "volume=\"soft\"", "Says the words softly.\nvolume can also be x-soft."),
            Around("prosody", "volume=\"loud\"", "Says the words loudly.\nvolume can also be x-loud."),

            Around("style", "name=\"whispering\"", "Says the words in that style.\nGemini takes any description, such as \"whispering urgently\". Azure takes only the styles its voice has. Chirp ignores it."),

            Alone("<sound name=\"sigh\"/>", SoundTooltip("A sigh")),
            Alone("<sound name=\"laugh\"/>", SoundTooltip("A laugh")),
            Alone("<sound name=\"gasp\"/>", SoundTooltip("A gasp")),
            Alone("<sound name=\"breath\"/>", SoundTooltip("A breath")),
            Alone("<sound name=\"groan\"/>", SoundTooltip("A groan")),
            Alone("<sound name=\"cough\"/>", SoundTooltip("A cough")),

            Around("sub", "alias=\"said instead\"", "Says the alias in place of the words. The words are still what the captions show."),
            Around("say-as", "as=\"characters\"", "Spells the words out letter by letter.\nas can also be cardinal, ordinal or date. Gemini reads the words as written."),
            Around("phoneme", "ipa=\"ˈvæl.ɪ.ɡɑːr\"", "Pronounces the word as this IPA spelling says.\nGemini reads the word as written."),
        };

        const string k_NotATag = "\nNot a tag: Gemini acts on it as typed, and captions show it as typed.";

        static VomlTag Alone(string tag, string tooltip) => new(tag, "", tag, tooltip);

        static VomlTag Typed(string mark, string meaning, string tooltip) => new(mark, "", $"{mark}   {meaning}", tooltip + k_NotATag);

        static VomlTag Around(string name, string attributes, string tooltip)
        {
            var open = attributes.Length > 0 ? $"<{name} {attributes}>" : $"<{name}>";
            return new VomlTag(open, $"</{name}>", $"{open}…</{name}>", tooltip);
        }

        static string SoundTooltip(string what) =>
            $"{what}, made by the voice. Captions show it in square brackets.\nGemini only. It also knows " +
            "chuckle, giggle, sniff, sob, yawn and scream.";

        /// <summary>Puts the tag into <paramref name="text"/> where the caret or the selection is.</summary>
        /// <param name="text">The markup to change.</param>
        /// <param name="from">One end of the selection; either end may come first, and both are kept inside the text.</param>
        /// <param name="to">The other end; the same as <paramref name="from"/> for a caret.</param>
        /// <returns>
        /// The new text, and what to select in it. A tag that stands alone replaces the selection and leaves the
        /// caret after it. One that goes around words keeps the selected words inside it, or
        /// <see cref="Placeholder"/> when there are none, and selects them.
        /// </returns>
        public (string Text, int From, int To) InsertInto(string text, int from, int to)
        {
            text ??= "";
            from = Mathf.Clamp(from, 0, text.Length);
            to = Mathf.Clamp(to, 0, text.Length);
            if (from > to) (from, to) = (to, from);

            var words = !Wraps ? "" : from == to ? Placeholder : text.Substring(from, to - from);
            if (Capitalizes) words = words.ToUpperInvariant();
            var start = from + Open.Length;
            return (text.Substring(0, from) + Open + words + Close + text.Substring(to), start, start + words.Length);
        }
    }

    /// <summary>
    /// A popup that inserts a <see cref="VomlTag"/> into a markup field, at its caret or in place of its selection, as
    /// one undo step. It never holds a value: it always reads "&lt;Insert VOML Tag&gt;".
    /// </summary>
    public sealed class VomlTagMenu : VisualElement
    {
        const string k_UndoName = "Insert VOML Tag";

        readonly TextField m_Field;
        readonly SerializedProperty m_Markup;
        (int From, int To)? m_Selection;

        /// <summary>Makes the menu for one markup field.</summary>
        /// <param name="field">The field the tag goes into, bound to <paramref name="markup"/>.</param>
        /// <param name="markup">The string property the field edits.</param>
        public VomlTagMenu(TextField field, SerializedProperty markup)
        {
            m_Field = field;
            m_Markup = markup;
            focusable = true;
            tooltip = "Insert a markup tag at the caret, or around or in place of the selected words.";

            AddToClassList("unity-base-field");
            AddToClassList("unity-base-popup-field");
            AddToClassList("unity-popup-field");
            var input = new VisualElement();
            input.AddToClassList("unity-base-field__input");
            input.AddToClassList("unity-base-popup-field__input");
            input.AddToClassList("unity-popup-field__input");
            var text = new TextElement { text = "<Insert VOML Tag>", enableRichText = false, pickingMode = PickingMode.Ignore };
            text.AddToClassList("unity-base-popup-field__text");
            var arrow = new VisualElement { pickingMode = PickingMode.Ignore };
            arrow.AddToClassList("unity-base-popup-field__arrow");
            input.Add(text);
            input.Add(arrow);
            Add(input);

            // The field gives up its caret with its focus, which this menu takes when it is clicked.
            field.RegisterCallback<FocusOutEvent>(_ => m_Selection = (field.cursorIndex, field.selectIndex), TrickleDown.TrickleDown);

            input.RegisterCallback<PointerDownEvent>(e =>
            {
                if (e.button != 0) return;
                Focus();
                Show(input.worldBound);
                e.StopPropagation();
            });
            RegisterCallback<NavigationSubmitEvent>(e =>
            {
                Show(input.worldBound);
                e.StopPropagation();
            });
        }

        void Show(Rect rect)
        {
            var items = VomlTag.Common.Select(t => new PickerItem(t.Label, t.Label, null, null, t.Tooltip)).ToList();
            new VoicePickerField.Dropdown(k_UndoName, items, label => InsertTag(VomlTag.Common.First(t => t.Label == label))).Show(rect);
        }

        /// <summary>Inserts <paramref name="tag"/> where the field's caret or selection last was, or at the end if it never had one.</summary>
        internal void InsertTag(VomlTag tag)
        {
            var target = m_Markup.serializedObject;
            if (!target.targetObject) return;
            target.Update();

            var text = m_Markup.stringValue ?? "";
            var (from, to) = m_Selection ?? (text.Length, text.Length);
            var inserted = tag.InsertInto(text, from, to);

            // A group of its own, so that undoing it leaves whatever was typed just before.
            Undo.IncrementCurrentGroup();
            m_Markup.stringValue = inserted.Text;
            target.ApplyModifiedProperties();
            Undo.SetCurrentGroupName(k_UndoName);
            Undo.IncrementCurrentGroup();

            m_Selection = (inserted.From, inserted.To);
            m_Field.SetValueWithoutNotify(inserted.Text);
            m_Field.Focus();
            // Taking focus selects the whole field, so the selection is made after it.
            m_Field.schedule.Execute(() => m_Field.textSelection.SelectRange(inserted.To, inserted.From));
        }
    }
}
