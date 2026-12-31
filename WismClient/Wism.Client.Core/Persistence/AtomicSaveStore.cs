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
            var replacing = false;
            var keepSibling = false;
            try
            {
                files.WriteDurable(temporaryPath, contents);
                replacing = files.Exists(path);
                if (replacing) PublishReplacement(temporaryPath, path);
                else files.Move(temporaryPath, path);
            }
            catch (IOException error) when (replacing)
            {
                // ReplaceFile without a backup can unlink the destination before
                // failing. Never discard the last durable copy in that state.
                keepSibling = true;
                try
                {
                    if (files.Exists(path))
                        keepSibling = false;
                    else if (error.HResult == unchecked((int)0x80070498))
                    {
                        // ERROR_UNABLE_TO_MOVE_REPLACEMENT: a non-overwriting
                        // rename can finish publication without another capture.
                        files.Move(temporaryPath, path);
                        return;
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                throw;
            }
            finally
            {
                // A failed cleanup must not replace the original storage exception.
                try { if (!keepSibling && files.Exists(temporaryPath)) files.Delete(temporaryPath); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private void PublishReplacement(string temporaryPath, string path)
        {
            // Retry only the atomic operation. Keep the durable sibling and the
            // published file intact, and never repeat capture or turn startup.
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    files.Replace(temporaryPath, path);
                    return;
                }
                catch (IOException error) when (attempt < 2 && IsTransientReplacement(error)
                    && files.Exists(temporaryPath) && files.Exists(path))
                {
                    System.Threading.Thread.Sleep(attempt == 0 ? 10 : 30);
                }
            }
        }

        private static bool IsTransientReplacement(IOException error)
        {
            // Windows sharing / lock violations and ERROR_UNABLE_TO_REMOVE_REPLACED.
            // Other replacement failures can leave an ambiguous commit state.
            return error.HResult == unchecked((int)0x80070020) ||
                   error.HResult == unchecked((int)0x80070021) ||
                   error.HResult == unchecked((int)0x80070497);
        }
    }
}
