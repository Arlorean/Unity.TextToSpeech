using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace TextToSpeech.Editor
{
    public static class WavUtility
    {
        public static bool IsWav(byte[] data) =>
            data != null && data.Length >= 12
            && data[0] == 'R' && data[1] == 'I' && data[2] == 'F' && data[3] == 'F'
            && data[8] == 'W' && data[9] == 'A' && data[10] == 'V' && data[11] == 'E';

        /// <summary>Returns <paramref name="data"/> unchanged if it is already a RIFF WAV; otherwise treats it as raw PCM and adds a header.</summary>
        public static byte[] EnsureWav(byte[] data, int sampleRate, int channels = 1, int bitsPerSample = 16)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            if (IsWav(data)) return data;

            var blockAlign = channels * bitsPerSample / 8;
            using var ms = new MemoryStream(44 + data.Length);
            using (var w = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true))
            {
                w.Write(Encoding.ASCII.GetBytes("RIFF"));
                w.Write(36 + data.Length);
                w.Write(Encoding.ASCII.GetBytes("WAVE"));
                w.Write(Encoding.ASCII.GetBytes("fmt "));
                w.Write(16);                        // PCM fmt chunk size
                w.Write((short)1);                  // PCM
                w.Write((short)channels);
                w.Write(sampleRate);
                w.Write(sampleRate * blockAlign);   // byte rate
                w.Write((short)blockAlign);
                w.Write((short)bitsPerSample);
                w.Write(Encoding.ASCII.GetBytes("data"));
                w.Write(data.Length);
                w.Write(data);
            }
            return ms.ToArray();
        }

        /// <summary>Reads the fmt chunk of a RIFF WAV.</summary>
        public static bool TryGetFormat(byte[] wav, out int sampleRate, out int channels, out int bitsPerSample)
        {
            sampleRate = channels = bitsPerSample = 0;
            if (!IsWav(wav)) return false;
            var pos = 12;
            while (pos + 8 <= wav.Length)
            {
                var id = Encoding.ASCII.GetString(wav, pos, 4);
                var size = BitConverter.ToInt32(wav, pos + 4);
                if (id == "fmt " && pos + 8 + 16 <= wav.Length)
                {
                    channels = BitConverter.ToInt16(wav, pos + 10);
                    sampleRate = BitConverter.ToInt32(wav, pos + 12);
                    bitsPerSample = BitConverter.ToInt16(wav, pos + 22);
                    return true;
                }
                if (size < 0) return false;
                pos += 8 + size + (size & 1);   // chunks are word-aligned
            }
            return false;
        }

        // ---------------------------------------------------------------- Chunks

        /// <summary>
        /// Every chunk after the RIFF/WAVE header, in file order (C2PA and unknown chunks included). A chunk whose size
        /// runs past the end of the file is cut at the end of the file.
        /// </summary>
        public static List<(string Id, byte[] Data)> ReadChunks(byte[] wav)
        {
            if (!IsWav(wav)) throw new FormatException("Not a RIFF WAVE file.");
            var chunks = new List<(string, byte[])>();
            var pos = 12;
            while (pos + 8 <= wav.Length)
            {
                var id = Encoding.ASCII.GetString(wav, pos, 4);
                var size = (long)BitConverter.ToUInt32(wav, pos + 4);
                var available = wav.Length - (pos + 8);
                var length = (int)Math.Min(size, available);
                var data = new byte[length];
                Buffer.BlockCopy(wav, pos + 8, data, 0, length);
                chunks.Add((id, data));
                pos += 8 + length + (length & 1);
            }
            return chunks;
        }

        /// <summary>Writes a RIFF WAVE file from chunks, with the RIFF size set and odd-sized chunks padded.</summary>
        public static byte[] WriteChunks(IEnumerable<(string Id, byte[] Data)> chunks)
        {
            using var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true))
            {
                w.Write(Encoding.ASCII.GetBytes("RIFF"));
                w.Write(0);                                   // patched below
                w.Write(Encoding.ASCII.GetBytes("WAVE"));
                foreach (var (id, data) in chunks)
                {
                    if (id == null || id.Length != 4) throw new ArgumentException($"Chunk id '{id}' must be 4 characters.");
                    w.Write(Encoding.ASCII.GetBytes(id));
                    w.Write(data.Length);
                    w.Write(data);
                    if ((data.Length & 1) == 1) w.Write((byte)0);
                }
            }
            var bytes = ms.ToArray();
            BitConverter.GetBytes(bytes.Length - 8).CopyTo(bytes, 4);
            return bytes;
        }

        /// <summary>The PCM samples of a 16-bit WAV, all channels interleaved.</summary>
        public static bool TryGetPcm16(byte[] wav, out short[] samples, out int sampleRate, out int channels)
        {
            samples = null;
            if (!TryGetFormat(wav, out sampleRate, out channels, out var bits) || bits != 16 || channels < 1) return false;
            foreach (var (id, data) in ReadChunks(wav))
            {
                if (id != "data") continue;
                samples = new short[data.Length / 2];
                Buffer.BlockCopy(data, 0, samples, 0, samples.Length * 2);
                return true;
            }
            return false;
        }

        /// <summary>The clip length in seconds from the fmt and data chunks, or 0 when it can't be read.</summary>
        public static float Duration(byte[] wav)
        {
            if (!TryGetFormat(wav, out var rate, out var channels, out var bits) || rate <= 0 || channels <= 0 || bits <= 0) return 0;
            foreach (var (id, data) in ReadChunks(wav))
                if (id == "data") return data.Length / (float)(channels * (bits / 8)) / rate;
            return 0;
        }

        // ---------------------------------------------------------------- Clip metadata

        /// <summary>The custom chunk holding <see cref="WavMetadata"/> as UTF-8 JSON.</summary>
        public const string MetadataChunkId = "vomd";

        /// <summary>
        /// Returns a copy of <paramref name="wav"/> with captions and metadata embedded after its other chunks:
        /// LIST/INFO (INAM caption, IART actor, ICMT model · voice, ISFT, ICRD), "cue " plus LIST/adtl (one labelled
        /// region per caption segment) and "vomd" (the full JSON). Any earlier LIST/INFO, LIST/adtl, cue and vomd
        /// chunks are dropped first, so applying it twice gives the same bytes. Players and Unity's importer skip
        /// chunks they don't know; the audio is untouched.
        /// </summary>
        public static byte[] WithMetadata(byte[] wav, WavMetadata meta)
        {
            if (meta == null) throw new ArgumentNullException(nameof(meta));
            TryGetFormat(wav, out var sampleRate, out _, out _);
            var chunks = ReadChunks(wav);
            chunks.RemoveAll(c => IsMetadataChunk(c.Id, c.Data));

            var info = new List<(string, string)>
            {
                ("INAM", meta.CaptionText),
                ("IART", meta.actorName),
                ("ICMT", string.Join(" · ", NonEmpty(meta.model, meta.voice))),
                ("ISFT", "Unity Text to Speech"),
                ("ICRD", CreationDate(meta.createdUtc)),
            };
            chunks.Add(("LIST", InfoList(info)));

            if (meta.captions.Count > 0 && sampleRate > 0)
            {
                chunks.Add(("cue ", CueChunk(meta.captions, sampleRate)));
                chunks.Add(("LIST", AdtlList(meta.captions, sampleRate)));
            }
            chunks.Add((MetadataChunkId, Encoding.UTF8.GetBytes(meta.ToJson())));
            return WriteChunks(chunks);
        }

        /// <summary>The embedded metadata, or null when the WAV has no (readable) "vomd" chunk.</summary>
        public static WavMetadata TryReadMetadata(byte[] wav)
        {
            if (!IsWav(wav)) return null;
            foreach (var (id, data) in ReadChunks(wav))
            {
                if (id != MetadataChunkId) continue;
                try { return WavMetadata.FromJson(Encoding.UTF8.GetString(data)); }
                catch (FormatException) { return null; }
            }
            return null;
        }

        static bool IsMetadataChunk(string id, byte[] data)
        {
            if (id == MetadataChunkId || id == "cue ") return true;
            if (id != "LIST" || data.Length < 4) return false;
            var type = Encoding.ASCII.GetString(data, 0, 4);
            return type == "INFO" || type == "adtl";
        }

        static IEnumerable<string> NonEmpty(params string[] values)
        {
            foreach (var v in values)
                if (!string.IsNullOrEmpty(v)) yield return v;
        }

        static string CreationDate(string createdUtc) =>
            DateTime.TryParse(createdUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t)
                ? t.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                : null;

        /// <summary>A UTF-8 string with its terminating zero.</summary>
        static byte[] ZString(string s)
        {
            var text = Encoding.UTF8.GetBytes(s ?? "");
            var bytes = new byte[text.Length + 1];
            text.CopyTo(bytes, 0);
            return bytes;
        }

        static void WriteSubChunk(BinaryWriter w, string id, byte[] data)
        {
            w.Write(Encoding.ASCII.GetBytes(id));
            w.Write(data.Length);
            w.Write(data);
            if ((data.Length & 1) == 1) w.Write((byte)0);
        }

        static byte[] InfoList(List<(string Id, string Value)> fields)
        {
            using var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true))
            {
                w.Write(Encoding.ASCII.GetBytes("INFO"));
                foreach (var (id, value) in fields)
                    if (!string.IsNullOrEmpty(value)) WriteSubChunk(w, id, ZString(value));
            }
            return ms.ToArray();
        }

        static int Frame(float seconds, int sampleRate) => Math.Max(0, (int)Math.Round(seconds * sampleRate));

        static byte[] CueChunk(List<CaptionSegment> captions, int sampleRate)
        {
            using var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true))
            {
                w.Write(captions.Count);
                for (var i = 0; i < captions.Count; i++)
                {
                    var frame = Frame(captions[i].start, sampleRate);
                    w.Write(i + 1);                              // dwName: the cue id
                    w.Write(frame);                              // dwPosition
                    w.Write(Encoding.ASCII.GetBytes("data"));    // fccChunk
                    w.Write(0);                                  // dwChunkStart
                    w.Write(0);                                  // dwBlockStart
                    w.Write(frame);                              // dwSampleOffset
                }
            }
            return ms.ToArray();
        }

        static byte[] AdtlList(List<CaptionSegment> captions, int sampleRate)
        {
            using var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true))
            {
                w.Write(Encoding.ASCII.GetBytes("adtl"));
                for (var i = 0; i < captions.Count; i++)
                {
                    var c = captions[i];
                    var text = ZString(c.text);

                    var labl = new byte[4 + text.Length];
                    BitConverter.GetBytes(i + 1).CopyTo(labl, 0);
                    text.CopyTo(labl, 4);
                    WriteSubChunk(w, "labl", labl);

                    using var lt = new MemoryStream();
                    using (var lw = new BinaryWriter(lt, Encoding.ASCII, leaveOpen: true))
                    {
                        lw.Write(i + 1);                                                  // dwName
                        lw.Write(Math.Max(0, Frame(c.end, sampleRate) - Frame(c.start, sampleRate)));   // dwSampleLength
                        lw.Write(Encoding.ASCII.GetBytes("rgn "));                        // dwPurposeID
                        lw.Write((short)0); lw.Write((short)0); lw.Write((short)0);       // country, language, dialect
                        lw.Write((ushort)65001);                                         // code page: UTF-8
                        lw.Write(text);
                    }
                    WriteSubChunk(w, "ltxt", lt.ToArray());
                }
            }
            return ms.ToArray();
        }
    }
}
