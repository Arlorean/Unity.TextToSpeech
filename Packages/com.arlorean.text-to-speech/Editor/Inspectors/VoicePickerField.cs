using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor.IMGUI.Controls;
using UnityEngine;
using UnityEngine.UIElements;

namespace TextToSpeech.Editor
{
    /// <summary>
    /// One entry in a fixed list. <see cref="Groups"/> is the submenu path (e.g. Female › United Kingdom (GB));
    /// <see cref="Display"/> is the field's text once picked (defaults to <see cref="Label"/>).
    /// A null <see cref="Value"/> is a disabled message row (e.g. "No neutral voices").
    /// </summary>
    public readonly struct PickerItem
    {
        public readonly string Value, Label;
        /// <summary>Shown when hovering the item in the dropdown (and on the field while it's picked).</summary>
        public readonly string Tooltip;
        /// <summary>
        /// True for the stored value that <see cref="WithCurrent"/> added because the filters exclude it: it's listed
        /// so it isn't lost, but it drops out once something else is picked.
        /// </summary>
        public readonly bool Stale;
        readonly string[] m_Groups;
        readonly string m_Display;

        public PickerItem(string value, string label, string group = null)
            : this(value, label, group == null ? null : new[] { group }, null) { }

        public PickerItem(string value, string label, string[] groups, string display, string tooltip = null)
            : this(value, label, groups?.Where(g => !string.IsNullOrEmpty(g)).ToArray(), display, tooltip, false) { }

        PickerItem(string value, string label, string[] groups, string display, string tooltip, bool stale)
        {
            Value = value;
            Label = label;
            m_Groups = groups;
            m_Display = display;
            Tooltip = tooltip;
            Stale = stale;
        }

        public IReadOnlyList<string> Groups => m_Groups ?? Array.Empty<string>();
        public string Display => m_Display ?? Label;
        public bool Enabled => Value != null;

        public static PickerItem Message(string text) => new(null, text);

        PickerItem AsStale() => new(Value, Label, m_Groups, m_Display, Tooltip, true);

        /// <summary>
        /// The list with the stored value guaranteed present: when it isn't among <paramref name="items"/>,
        /// <paramref name="extra"/> (or "{value} (not in list)") is put first, marked <see cref="Stale"/>, so the
        /// value is shown, never lost.
        /// </summary>
        public static List<PickerItem> WithCurrent(IEnumerable<PickerItem> items, string current, PickerItem? extra = null)
        {
            var list = items.ToList();
            current ??= "";
            if (list.Any(i => i.Enabled && string.Equals(i.Value, current, StringComparison.OrdinalIgnoreCase))) return list;
            list.Insert(0, (extra ?? new PickerItem(current, current.Length == 0 ? "(none)" : $"{current} (not in list)")).AsStale());
            return list;
        }

        /// <summary>The item matching <paramref name="value"/> (ignoring case), if any.</summary>
        public static PickerItem? Find(IEnumerable<PickerItem> items, string value)
        {
            foreach (var i in items)
                if (i.Enabled && string.Equals(i.Value, value ?? "", StringComparison.OrdinalIgnoreCase)) return i;
            return null;
        }

        /// <summary>
        /// The enabled value <paramref name="step"/> places after <paramref name="current"/> in <paramref name="ordered"/>,
        /// clamped at the ends; the first (or last) when <paramref name="current"/> isn't listed. Null when nothing is enabled.
        /// </summary>
        public static string Step(IEnumerable<PickerItem> ordered, string current, int step)
        {
            var values = ordered.Where(i => i.Enabled).Select(i => i.Value).ToList();
            if (values.Count == 0) return null;
            var index = values.FindIndex(v => string.Equals(v, current ?? "", StringComparison.OrdinalIgnoreCase));
            if (index < 0) return step > 0 ? values[0] : values[^1];
            return values[Mathf.Clamp(index + step, 0, values.Count - 1)];
        }
    }

    /// <summary>
    /// Up/Down arrow stepping for a focused popup field: picks the previous or next item without opening the list.
    /// Swallows the matching navigation events so focus stays on the field.
    /// </summary>
    static class ArrowStepping
    {
        public static void Register(VisualElement field, Action<int> step)
        {
            field.RegisterCallback<KeyDownEvent>(e =>
            {
                var dir = e.keyCode switch { KeyCode.UpArrow => -1, KeyCode.DownArrow => 1, _ => 0 };
                if (dir == 0 || (e.modifiers & ~EventModifiers.FunctionKey) != EventModifiers.None) return;
                step(dir);
                e.StopPropagation();
                field.focusController?.IgnoreEvent(e);
            }, TrickleDown.TrickleDown);
            field.RegisterCallback<NavigationMoveEvent>(e =>
            {
                if (e.direction is not (NavigationMoveEvent.Direction.Up or NavigationMoveEvent.Direction.Down)) return;
                e.StopPropagation();
                field.focusController?.IgnoreEvent(e);
            }, TrickleDown.TrickleDown);
        }
    }

    /// <summary>
    /// A labelled popup over a fixed list, opened as a searchable <see cref="AdvancedDropdown"/>. Items with Groups
    /// are nested in submenus (Female, Male, Neutral first, then A–Z). There is no free-text entry. While focused,
    /// Up/Down step through the items in the dropdown's order; Enter or Space opens it.
    /// </summary>
    public sealed class VoicePickerField : BaseField<string>
    {
        static readonly string[] k_GroupOrder = { "Female", "Male", "Neutral" };

        readonly Func<List<PickerItem>> m_Items;
        readonly Func<string> m_Get;
        readonly Action<string> m_Set;
        readonly TextElement m_Text;
        readonly string m_Title;
        readonly VisualElement m_Input;

        public VoicePickerField(string label, Func<List<PickerItem>> items, Func<string> get, Action<string> set)
            : this(label, items, get, set, new VisualElement()) { }

        VoicePickerField(string label, Func<List<PickerItem>> items, Func<string> get, Action<string> set, VisualElement input)
            : base(label, input)
        {
            m_Items = items;
            m_Get = get;
            m_Set = set;
            m_Title = label;
            m_Input = input;
            focusable = true;
            delegatesFocus = false;

            // Reuse the popup field's look so it matches the DropdownFields around it.
            AddToClassList(alignedFieldUssClassName);
            AddToClassList("unity-base-popup-field");
            AddToClassList("unity-popup-field");
            input.AddToClassList("unity-base-popup-field__input");
            input.AddToClassList("unity-popup-field__input");
            m_Text = new TextElement { pickingMode = PickingMode.Ignore };
            m_Text.AddToClassList("unity-base-popup-field__text");
            var arrow = new VisualElement { pickingMode = PickingMode.Ignore };
            arrow.AddToClassList("unity-base-popup-field__arrow");
            input.Add(m_Text);
            input.Add(arrow);

            input.RegisterCallback<PointerDownEvent>(e =>
            {
                if (e.button != 0) return;
                Focus();
                Show(input.worldBound);
                e.StopPropagation();
            });
            RegisterCallback<NavigationSubmitEvent>(e =>
            {
                Show(m_Input.worldBound);
                e.StopPropagation();
            });
            ArrowStepping.Register(this, StepBy);
        }

        /// <summary>The items as last built by <see cref="Refresh"/> (with the current value guaranteed present).</summary>
        public List<PickerItem> Items { get; private set; } = new();

        /// <summary>The picked item as last refreshed, or null when the stored value isn't listed at all.</summary>
        public PickerItem? Current { get; private set; }

        public void Refresh()
        {
            var current = m_Get() ?? "";
            Items = m_Items() ?? new List<PickerItem>();
            SetValueWithoutNotify(current);
            Current = PickerItem.Find(Items, current);
            m_Text.text = Current?.Display ?? (current.Length == 0 ? "(none)" : current);
            tooltip = Current?.Tooltip is { Length: > 0 } t ? $"{m_Text.text}\n{t}" : m_Text.text;
        }

        void StepBy(int step)
        {
            Refresh();
            var current = m_Get() ?? "";
            var next = PickerItem.Step(DisplayOrder(Items), current, step);
            if (next != null && !string.Equals(next, current, StringComparison.Ordinal)) m_Set(next);
        }

        void Show(Rect rect)
        {
            Refresh();
            var dropdown = new Dropdown(m_Title, Items, v =>
            {
                if (!string.Equals(v, m_Get(), StringComparison.Ordinal)) m_Set(v);
            });
            dropdown.Show(rect);
        }

        /// <summary>A submenu: its items in list order, then its subgroups sorted.</summary>
        sealed class Node
        {
            public readonly List<PickerItem> Items = new();
            public readonly Dictionary<string, Node> Children = new();

            public IEnumerable<string> SortedChildNames() => Children.Keys
                .OrderBy(g => Array.IndexOf(k_GroupOrder, g) is var k and >= 0 ? k : k_GroupOrder.Length)
                .ThenBy(g => g, StringComparer.CurrentCultureIgnoreCase);
        }

        static Node BuildTree(IEnumerable<PickerItem> items)
        {
            var tree = new Node();
            foreach (var item in items)
            {
                var node = tree;
                foreach (var group in item.Groups)
                {
                    if (!node.Children.TryGetValue(group, out var child)) node.Children[group] = child = new Node();
                    node = child;
                }
                node.Items.Add(item);
            }
            return tree;
        }

        /// <summary>The items in the order the dropdown shows them, submenus expanded in place.</summary>
        internal static List<PickerItem> DisplayOrder(IEnumerable<PickerItem> items)
        {
            var result = new List<PickerItem>();
            void Walk(Node node)
            {
                result.AddRange(node.Items);
                foreach (var name in node.SortedChildNames()) Walk(node.Children[name]);
            }
            Walk(BuildTree(items));
            return result;
        }

        internal sealed class Dropdown : AdvancedDropdown
        {
            /// <summary>AdvancedDropdownItem.tooltip is internal in Unity 6; set it by reflection when present.</summary>
            static readonly PropertyInfo s_Tooltip = typeof(AdvancedDropdownItem).GetProperty("tooltip",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

            readonly string m_Title;
            readonly List<PickerItem> m_Items;
            readonly Action<string> m_Picked;

            public Dropdown(string title, List<PickerItem> items, Action<string> picked) : base(new AdvancedDropdownState())
            {
                m_Title = title;
                m_Items = items;
                m_Picked = picked;
                minimumSize = new Vector2(320, Mathf.Clamp(60 + items.Count * 20, 120, 420));
            }

            sealed class ValueItem : AdvancedDropdownItem
            {
                public readonly string Value;
                public ValueItem(string label, string value, int id) : base(label) { Value = value; this.id = id; }
            }

            protected override AdvancedDropdownItem BuildRoot()
            {
                var id = 1;
                var root = new AdvancedDropdownItem(m_Title);
                Build(root, BuildTree(m_Items), ref id);
                return root;
            }

            static void Build(AdvancedDropdownItem parent, Node node, ref int id)
            {
                foreach (var item in node.Items) parent.AddChild(Make(item, id++));
                foreach (var name in node.SortedChildNames())
                {
                    var group = new AdvancedDropdownItem(name) { id = id++ };
                    parent.AddChild(group);
                    Build(group, node.Children[name], ref id);
                }
            }

            static AdvancedDropdownItem Make(PickerItem item, int id)
            {
                var made = new ValueItem(item.Label, item.Value, id) { enabled = item.Enabled };
                if (!string.IsNullOrEmpty(item.Tooltip) && s_Tooltip is { CanWrite: true })
                {
                    try { s_Tooltip.SetValue(made, item.Tooltip); }
                    catch (Exception) { /* tooltips are a nicety; the list still works without them */ }
                }
                return made;
            }

            protected override void ItemSelected(AdvancedDropdownItem item)
            {
                if (item is ValueItem v && v.Value != null) m_Picked(v.Value);
            }
        }
    }

    /// <summary>
    /// A DropdownField over a short fixed list of (value, label) pairs. An unknown stored value shows as "(not in list)".
    /// While focused, Up/Down pick the previous or next choice without opening the list.
    /// </summary>
    public sealed class ChoiceField : DropdownField
    {
        readonly Func<List<PickerItem>> m_Items;
        readonly Func<string> m_Get;
        Dictionary<string, string> m_Labels = new();

        public ChoiceField(string label, Func<List<PickerItem>> items, Func<string> get, Action<string> set) : base(label)
        {
            m_Items = items;
            m_Get = get;
            AddToClassList(alignedFieldUssClassName);
            formatListItemCallback = LabelOf;
            formatSelectedValueCallback = LabelOf;
            this.RegisterValueChangedCallback(e =>
            {
                if (e.target != this || e.newValue == null) return;
                if (!string.Equals(e.newValue, m_Get() ?? "", StringComparison.Ordinal)) set(e.newValue);
            });
            ArrowStepping.Register(this, step =>
            {
                Refresh();
                var next = PickerItem.Step(Items, m_Get() ?? "", step);
                if (next != null && !string.Equals(next, value, StringComparison.Ordinal)) value = next;
            });
        }

        /// <summary>The items as last built by <see cref="Refresh"/> (enabled only, current value guaranteed present).</summary>
        public List<PickerItem> Items { get; private set; } = new();

        string LabelOf(string value) => value != null && m_Labels.TryGetValue(value, out var l) ? l : value;

        public void Refresh()
        {
            var current = m_Get() ?? "";
            Items = PickerItem.WithCurrent(m_Items() ?? new List<PickerItem>(), current).Where(i => i.Enabled).ToList();
            m_Labels = new Dictionary<string, string>();
            foreach (var i in Items) m_Labels[i.Value] = i.Label;
            choices = Items.Select(i => i.Value).ToList();
            SetValueWithoutNotify(PickerItem.Find(Items, current)?.Value ?? current);
        }
    }
}
