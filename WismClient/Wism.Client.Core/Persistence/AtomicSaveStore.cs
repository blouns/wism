using System;
using System.IO;
using System.Text;

namespace Wism.Client.Persistence
{
    public interface IAtomicSaveFileSystem
    {
        bool Exists(string path);
        string ReadAllText(string path);
        void CreateDirectory(string path);
        void WriteDurable(string path, string contents);
        void Replace(string source, string destination);
        void Move(string source, string destination);
        void Delete(string path);
    }

    public sealed class PhysicalSaveFileSystem : IAtomicSaveFileSystem
    {
        public bool Exists(string path) => File.Exists(path);
        public string ReadAllText(string path) => File.ReadAllText(path);
        public void CreateDirectory(string path) => Directory.CreateDirectory(path);
        public void Replace(string source, string destination) => File.Replace(source, destination, null);
        public void Move(string source, string destination) => File.Move(source, destination);
        public void Delete(string path) => File.Delete(path);

        public void WriteDurable(string path, string contents)
        {
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
            {
                writer.Write(contents);
                writer.Flush();
                stream.Flush(true);
            }
        }
    }

    // Extracted from the Unity save transaction; never truncates the published file.
    public sealed class AtomicSaveStore
    {
        private readonly IAtomicSaveFileSystem files;

        public AtomicSaveStore(IAtomicSaveFileSystem files = null)
        {
            this.files = files ?? new PhysicalSaveFileSystem();
        }

        public bool Exists(string path) => files.Exists(path);
        public string Read(string path) => files.ReadAllText(path);

        public void Write(string path, string contents)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("A save path is required.", nameof(path));
            if (contents == null) throw new ArgumentNullException(nameof(contents));
            path = Path.GetFullPath(path);
            files.CreateDirectory(Path.GetDirectoryName(path));
            var temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                files.WriteDurable(temporaryPath, contents);
                if (files.Exists(path)) files.Replace(temporaryPath, path);
                else files.Move(temporaryPath, path);
            }
            finally
            {
                // A failed cleanup must not replace the original storage exception.
                try { if (files.Exists(temporaryPath)) files.Delete(temporaryPath); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
