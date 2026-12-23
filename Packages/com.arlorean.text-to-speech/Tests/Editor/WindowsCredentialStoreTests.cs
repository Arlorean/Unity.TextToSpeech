#if UNITY_EDITOR_WIN
using System;
using NUnit.Framework;
using TextToSpeech.Editor;

namespace TextToSpeech.Tests
{
    /// <summary>Round trips through Windows Credential Manager, under a throwaway name so no real key is touched.</summary>
    public class WindowsCredentialStoreTests
    {
        static readonly string s_Target = "com.arlorean.text-to-speech/unit-test-" + Guid.NewGuid().ToString("N");

        [TearDown]
        public void Cleanup() => WindowsCredentialStore.Delete(s_Target);

        [Test]
        public void Secret_IsReadBackReplacedAndRemoved()
        {
            Assert.IsNull(WindowsCredentialStore.Get(s_Target));
            WindowsCredentialStore.Set(s_Target, "not-a-real-key");
            Assert.AreEqual("not-a-real-key", WindowsCredentialStore.Get(s_Target));
            WindowsCredentialStore.Set(s_Target, "another");
            Assert.AreEqual("another", WindowsCredentialStore.Get(s_Target));
            WindowsCredentialStore.Delete(s_Target);
            Assert.IsNull(WindowsCredentialStore.Get(s_Target));
        }

        [Test]
        public void EmptySecret_IsRefused() =>
            Assert.Throws<ArgumentException>(() => WindowsCredentialStore.Set(s_Target, ""));
    }
}
#endif
