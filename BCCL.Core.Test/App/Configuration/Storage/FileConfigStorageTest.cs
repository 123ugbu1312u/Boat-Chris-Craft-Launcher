using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using BCCL.Core.App.Configuration.Storage;
using BCCL.Core.IO;

namespace BCCL.Core.Test.App.Configuration.Storage;

[TestClass]
public class FileConfigStorageTest
{
    [TestMethod]
    public void Stop_ShouldPersistQueuedWrite()
    {
        var provider = new TestFileProvider();
        var storage = new FileConfigStorage(provider);

        storage.SetValue("JvmArgs", "-Xmx2G");
        storage.Stop();

        Assert.AreEqual("-Xmx2G", provider.Get<string>("JvmArgs"));
    }

    [TestMethod]
    public void Stop_RetriesUnsavedSettingsAndSkipsCleanFiles()
    {
        using var failed = new ManualResetEventSlim();
        var provider = new TestFileProvider { OnSync = count =>
        {
            if (count != 1) return;
            failed.Set();
            throw new IOException("Temporary sharing conflict");
        } };
        var storage = new FileConfigStorage(provider);
        storage.SetValue("TestSetting", "pending");
        try { Assert.IsTrue(failed.Wait(TimeSpan.FromSeconds(5))); }
        finally { storage.Stop(); }
        Assert.AreEqual(2, provider.SyncCount);
        Assert.AreEqual("pending", provider.Get<string>("TestSetting"));

        var clean = new TestFileProvider();
        new FileConfigStorage(clean).Stop();
        Assert.AreEqual(0, clean.SyncCount);
    }

    [TestMethod]
    public void QueuedWriteIsFlushedWithoutAnotherConfigChange()
    {
        using var first = new ManualResetEventSlim();
        using var second = new ManualResetEventSlim();
        var provider = new TestFileProvider { OnSync = count => (count == 1 ? first : second).Set() };
        var storage = new FileConfigStorage(provider);
        try
        {
            storage.SetValue("TestSetting", "first");
            Assert.IsTrue(first.Wait(TimeSpan.FromSeconds(5)));
            storage.SetValue("TestSetting", "second");
            Assert.IsTrue(second.Wait(TimeSpan.FromSeconds(15)));
            Assert.AreEqual("second", provider.Get<string>("TestSetting"));
        }
        finally { storage.Stop(); }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void TwoWindowsPreserveIndependentEdits(bool yaml)
    {
        var root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var path = Path.Combine(root, yaml ? "config.yml" : "config.json");
            IKeyValueFileProvider Open() => yaml ? new YamlFileProvider(path) : new JsonFileProvider(path);
            var initial = Open();
            initial.Set("Deleted", "old");
            initial.Set("Untouched", "keep");
            initial.Sync();

            var first = new FileConfigStorage(Open());
            var second = new FileConfigStorage(Open());
            first.Delete("Deleted");
            first.SetValue("FirstWindow", "one");
            second.SetValue("SecondWindow", "two");
            first.Stop();
            second.Stop();

            var saved = Open();
            Assert.AreEqual("one", saved.Get<string>("FirstWindow"));
            Assert.AreEqual("two", saved.Get<string>("SecondWindow"));
            Assert.AreEqual("keep", saved.Get<string>("Untouched"));
            Assert.IsFalse(saved.Exists("Deleted"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [TestMethod]
    public void AtomicConfigWriteAndPermissionProbePreserveExistingFiles()
    {
        var root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var sentinel = Path.Combine(root, "CheckPermission");
            File.WriteAllText(sentinel, "keep");
            for (var i = 0; i < 5; i++) Directories.CheckWriteAccess(root);
            Assert.AreEqual("keep", File.ReadAllText(sentinel));

            var path = Path.Combine(root, "config.v1.json");
            File.WriteAllText(path, "{\"test\":\"old\"}");
            var provider = new TestAtomicFileProvider(path);
            provider.Set("test", "new");
            Assert.ThrowsExactly<IOException>(provider.Sync);
            Assert.AreEqual("old", new JsonFileProvider(path).Get<string>("test"));
            Assert.AreEqual(2, Directory.EnumerateFiles(root).Count());
            provider.FailWrite = false;
            provider.Sync();
            Assert.AreEqual("new", new JsonFileProvider(path).Get<string>("test"));
            Assert.AreEqual("old", new JsonFileProvider(path + ".bak").Get<string>("test"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private sealed class TestFileProvider : IKeyValueFileProvider
    {
        private readonly Dictionary<string, object?> _values = [];
        public Action<int>? OnSync { get; init; }
        public int SyncCount { get; private set; }

        public string FilePath => "test://config";

        public T Get<T>(string key) => (T)_values[key]!;

        public void Set<T>(string key, T value) => _values[key] = value;

        public bool Exists(string key) => _values.ContainsKey(key);

        public void Remove(string key) => _values.Remove(key);

        public void Sync()
        {
            SyncCount++;
            OnSync?.Invoke(SyncCount);
        }
    }

    private sealed class TestAtomicFileProvider(string path) : JsonFileProvider(path)
    {
        public bool FailWrite { get; set; } = true;

        protected override void WriteToStream(Stream stream)
        {
            if (!FailWrite)
            {
                base.WriteToStream(stream);
                return;
            }
            stream.WriteByte(0);
            throw new IOException("Temporary write interrupted");
        }
    }
}
