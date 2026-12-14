using System.Collections.Generic;

namespace TextToSpeech.Editor
{
    public enum PauseLength { Short, Medium, Long }
    public enum EmphLevel { Moderate, Strong }

    // Plain sealed classes rather than records, which need an extra compiler shim in Unity.
    public abstract class VomlNode { }
    public abstract class VomlContainer : VomlNode { public List<VomlNode> Children = new(); }

    public sealed class VomlText : VomlNode { public string Text; }
    public sealed class VomlPause : VomlNode { public PauseLength Length = PauseLength.Medium; public int? Ms; }
    public sealed class VomlSound : VomlNode { public string Name; }
    public sealed class VomlEmph : VomlContainer { public EmphLevel Level = EmphLevel.Moderate; }
    public sealed class VomlProsody : VomlContainer { public string Rate, Pitch, Volume; }
    public sealed class VomlStyle : VomlContainer { public string Name; public float Degree = 1f; }
    public sealed class VomlPhoneme : VomlNode { public string Ipa, Text; }
    public sealed class VomlSub : VomlNode { public string Alias, Text; }
    public sealed class VomlSayAs : VomlNode { public string As, Text; }
    public sealed class VomlDocument : VomlContainer { }

    public static class VomlNodeExtensions
    {
        public static bool IsBlank(this VomlNode node) => node is VomlText t && string.IsNullOrWhiteSpace(t.Text);

        /// <summary>The container's only non-whitespace child, or null if it has none or several.</summary>
        public static VomlNode SoleChild(this VomlContainer container)
        {
            VomlNode sole = null;
            foreach (var child in container.Children)
            {
                if (child.IsBlank()) continue;
                if (sole != null) return null;
                sole = child;
            }
            return sole;
        }
    }
}
