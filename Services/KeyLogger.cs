using System.IO;
using System.Text;
using System.Threading.Channels;

namespace Rebind.Services
{
    public static class KeyLogger
    {
        private static readonly string LogDirectory = Path.Combine(App.DataDirectory, "logs");
        public static string LogPath { get; } = Path.Combine(LogDirectory, "movement_debug.log");

        // Slow storage must never block the keyboard hook or grow an unbounded queue.
        private const int Capacity = 1024;
        private const int MaxLogBytes = 5 * 1024 * 1024;
        private static readonly Channel<string> Pending = Channel.CreateBounded<string>(
            new BoundedChannelOptions(Capacity)
            {
                SingleReader = true,
                FullMode = BoundedChannelFullMode.DropOldest
            });
        private static readonly Task Writer = Task.Run(WriteBatchesAsync);

        public static void Log(string message)
        {
            Pending.Writer.TryWrite($"[{DateTime.Now:HH:mm:ss.fff}] {message}");
        }

        private static async Task WriteBatchesAsync()
        {
            var batch = new StringBuilder();
            while (await Pending.Reader.WaitToReadAsync())
            {
                await Task.Delay(200);
                batch.Clear();
                for (int i = 0; i < Capacity && Pending.Reader.TryRead(out string? line); i++)
                    batch.AppendLine(line);

                try
                {
                    Directory.CreateDirectory(LogDirectory);
                    AppendBatch(LogPath, batch.ToString());
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        internal static void AppendBatch(string path, string batch, int limit = MaxLogBytes)
        {
            ReadOnlySpan<byte> data = Encoding.UTF8.GetBytes(batch);
            if (data.Length > limit)
            {
                // Keep complete lines, even if the cutoff falls inside a UTF-8 character.
                data = data[^(limit + 1)..];
                int end = data.IndexOf((byte)'\n');
                if (end < 0 || end == data.Length - 1) return;
                data = data[(end + 1)..];
            }

            using var log = File.Open(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
            if (log.Length + data.Length > limit)
            {
                // Older versions could produce much larger files. Bound the backup on first use.
                if (log.Length > limit)
                {
                    log.Seek(-limit - 1, SeekOrigin.End);
                    while (log.ReadByte() is not (-1 or '\n')) { }
                }
                using (var backup = File.Create(Path.ChangeExtension(path, "previous.log")))
                    log.CopyTo(backup);
                log.SetLength(0);
            }
            log.Seek(0, SeekOrigin.End);
            log.Write(data);
        }

        internal static void Shutdown()
        {
            Pending.Writer.TryComplete();
            Writer.Wait(TimeSpan.FromSeconds(1));
        }
    }
}
