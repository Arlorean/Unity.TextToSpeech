using System;
using UnityEditor;

namespace TextToSpeech.Editor
{
    static class AssetUtility
    {
        /// <summary>Creates an Assets/... folder (and its parents) through the AssetDatabase.</summary>
        public static void EnsureFolder(string assetFolder)
        {
            assetFolder = assetFolder.Replace('\\', '/').TrimEnd('/');
            if (AssetDatabase.IsValidFolder(assetFolder)) return;
            if (!assetFolder.StartsWith("Assets/", StringComparison.Ordinal))
                throw new ArgumentException($"'{assetFolder}' is not under Assets/.");
            var slash = assetFolder.LastIndexOf('/');
            var parent = assetFolder.Substring(0, slash);
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, assetFolder.Substring(slash + 1));
        }
    }
}
