using System.Security.Cryptography;
using System.Text;
using UnityEngine;

namespace TextToSpeech.Editor
{
    public static class ChangeHash
    {
        /// <summary>SHA-256 of markup, direction, backend, model, voice and the backend's voice profile.</summary>
        public static string Compute(DialogueLine line)
        {
            var backend = line.ResolvedBackend;
            var actor = line.actor;
            string model = "", voice = "", profile = "";
            if (actor != null)
            {
                switch (backend)
                {
                    case TtsBackendId.Gemini: model = actor.gemini.model; voice = actor.gemini.voice; profile = JsonUtility.ToJson(actor.gemini); break;
                    case TtsBackendId.ChirpHD: model = "chirp3-hd"; voice = actor.chirp.voiceName; profile = JsonUtility.ToJson(actor.chirp); break;
                    case TtsBackendId.Azure: model = "neural"; voice = actor.azure.voiceName; profile = JsonUtility.ToJson(actor.azure); break;
                }
            }
            var input = string.Join("\u001f", line.markup ?? "", line.direction ?? "", backend.ToString(), model ?? "", voice ?? "", profile);
            using var sha = SHA256.Create();
            var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(input));
            var sb = new StringBuilder(hash.Length * 2);
            foreach (var b in hash) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }
    }
}
