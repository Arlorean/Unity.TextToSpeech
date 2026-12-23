#if UNITY_EDITOR_WIN
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;

namespace TextToSpeech.Editor
{
    /// <summary>
    /// Secrets in Windows Credential Manager: generic credentials of the signed-in Windows user, kept on this
    /// machine, encrypted by Windows and shared by every Unity project that user opens.
    /// </summary>
    internal static class WindowsCredentialStore
    {
        const int CRED_TYPE_GENERIC = 1;
        const int CRED_PERSIST_LOCAL_MACHINE = 2;
        const int CRED_MAX_CREDENTIAL_BLOB_SIZE = 5 * 512;
        const int ERROR_NOT_FOUND = 1168;
        const string UserName = "Text to Speech for Unity";

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct CREDENTIAL
        {
            public int Flags;
            public int Type;
            public IntPtr TargetName;
            public IntPtr Comment;
            public long LastWritten;
            public int CredentialBlobSize;
            public IntPtr CredentialBlob;
            public int Persist;
            public int AttributeCount;
            public IntPtr Attributes;
            public IntPtr TargetAlias;
            public IntPtr UserName;
        }

        [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CredRead(string target, int type, int reservedFlag, out IntPtr credential);

        [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CredWrite(ref CREDENTIAL credential, int flags);

        [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CredDelete(string target, int type, int flags);

        [DllImport("advapi32.dll", SetLastError = false)]
        static extern void CredFree(IntPtr buffer);

        /// <summary>Reads one secret.</summary>
        /// <param name="target">The credential's name in Credential Manager.</param>
        /// <returns>The secret, or null when there is none or Windows refuses to read it, which is logged.</returns>
        public static string Get(string target)
        {
            if (!CredRead(target, CRED_TYPE_GENERIC, 0, out var ptr))
            {
                var error = Marshal.GetLastWin32Error();
                if (error != ERROR_NOT_FOUND)
                    Debug.LogWarning("Text to Speech: could not read Windows Credential Manager: " + new Win32Exception(error).Message);
                return null;
            }
            try
            {
                var credential = Marshal.PtrToStructure<CREDENTIAL>(ptr);
                if (credential.CredentialBlob == IntPtr.Zero || credential.CredentialBlobSize <= 0) return null;
                var bytes = new byte[credential.CredentialBlobSize];
                Marshal.Copy(credential.CredentialBlob, bytes, 0, bytes.Length);
                var secret = Encoding.Unicode.GetString(bytes);
                Array.Clear(bytes, 0, bytes.Length);
                return secret;
            }
            finally
            {
                CredFree(ptr);
            }
        }

        /// <summary>Saves one secret, replacing any already under that name.</summary>
        /// <param name="target">The credential's name in Credential Manager.</param>
        /// <param name="secret">The secret; not empty.</param>
        /// <exception cref="ArgumentException">The secret is empty or longer than Windows allows.</exception>
        /// <exception cref="Win32Exception">Windows refused to save it.</exception>
        public static void Set(string target, string secret)
        {
            if (string.IsNullOrEmpty(secret)) throw new ArgumentException("The key is empty.");
            var bytes = Encoding.Unicode.GetBytes(secret);
            if (bytes.Length > CRED_MAX_CREDENTIAL_BLOB_SIZE) throw new ArgumentException("The key is too long.");

            var blob = Marshal.AllocHGlobal(bytes.Length);
            var targetName = Marshal.StringToHGlobalUni(target);
            var userName = Marshal.StringToHGlobalUni(UserName);
            try
            {
                Marshal.Copy(bytes, 0, blob, bytes.Length);
                var credential = new CREDENTIAL
                {
                    Type = CRED_TYPE_GENERIC,
                    TargetName = targetName,
                    CredentialBlobSize = bytes.Length,
                    CredentialBlob = blob,
                    Persist = CRED_PERSIST_LOCAL_MACHINE,
                    UserName = userName,
                };
                if (!CredWrite(ref credential, 0))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows Credential Manager could not save the key.");
            }
            finally
            {
                for (var i = 0; i < bytes.Length; i++) Marshal.WriteByte(blob, i, 0);
                Array.Clear(bytes, 0, bytes.Length);
                Marshal.FreeHGlobal(blob);
                Marshal.FreeHGlobal(targetName);
                Marshal.FreeHGlobal(userName);
            }
        }

        /// <summary>Removes one secret; does nothing when there is none.</summary>
        /// <param name="target">The credential's name in Credential Manager.</param>
        /// <exception cref="Win32Exception">Windows refused to remove it.</exception>
        public static void Delete(string target)
        {
            if (CredDelete(target, CRED_TYPE_GENERIC, 0)) return;
            var error = Marshal.GetLastWin32Error();
            if (error != ERROR_NOT_FOUND)
                throw new Win32Exception(error, "Windows Credential Manager could not remove the key.");
        }
    }
}
#endif
