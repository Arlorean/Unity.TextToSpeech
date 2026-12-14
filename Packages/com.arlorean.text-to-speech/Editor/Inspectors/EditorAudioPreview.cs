using System;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace TextToSpeech.Editor
{
    /// <summary>
    /// Plays clips outside Play Mode. Unity has no public API for this, so it uses the internal
    /// UnityEditor.AudioUtil preview methods (resolved once) and falls back to a hidden AudioSource.
    /// </summary>
    public static class EditorAudioPreview
    {
        static bool s_Resolved;
        static MethodInfo s_Play, s_StopAll, s_IsPlaying;
        static AudioSource s_Fallback;
        static AudioClip s_Clip;

        public static bool UsingFallback { get; private set; }

        static void Resolve()
        {
            if (s_Resolved) return;
            s_Resolved = true;
            var type = typeof(AudioImporter).Assembly.GetType("UnityEditor.AudioUtil");
            const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            s_Play = type?.GetMethod("PlayPreviewClip", flags, null, new[] { typeof(AudioClip), typeof(int), typeof(bool) }, null);
            s_StopAll = type?.GetMethod("StopAllPreviewClips", flags, null, Type.EmptyTypes, null);
            s_IsPlaying = type?.GetMethod("IsPreviewClipPlaying", flags, null, Type.EmptyTypes, null);
            UsingFallback = s_Play == null || s_StopAll == null || s_IsPlaying == null;
        }

        /// <summary>The clip currently playing, or null.</summary>
        public static AudioClip Playing => IsPlaying ? s_Clip : null;

        public static bool IsPlaying
        {
            get
            {
                Resolve();
                if (!UsingFallback)
                {
                    try { return (bool)s_IsPlaying.Invoke(null, null); }
                    catch (Exception) { UsingFallback = true; }
                }
                return s_Fallback != null && s_Fallback.isPlaying;
            }
        }

        public static void Play(AudioClip clip)
        {
            if (clip == null) return;
            Stop();
            Resolve();
            s_Clip = clip;
            if (!UsingFallback)
            {
                try { s_Play.Invoke(null, new object[] { clip, 0, false }); return; }
                catch (Exception e)
                {
                    Debug.LogWarning($"Text to Speech: AudioUtil preview failed ({e.GetBaseException().Message}); using an AudioSource instead.");
                    UsingFallback = true;
                }
            }
            if (s_Fallback == null)
            {
                var go = EditorUtility.CreateGameObjectWithHideFlags("TextToSpeechPreview", HideFlags.HideAndDontSave, typeof(AudioSource));
                s_Fallback = go.GetComponent<AudioSource>();
                s_Fallback.playOnAwake = false;
            }
            s_Fallback.clip = clip;
            s_Fallback.Play();
        }

        public static void Stop()
        {
            Resolve();
            if (!UsingFallback)
            {
                try { s_StopAll.Invoke(null, null); }
                catch (Exception) { UsingFallback = true; }
            }
            if (s_Fallback != null) s_Fallback.Stop();
            s_Clip = null;
        }
    }
}
