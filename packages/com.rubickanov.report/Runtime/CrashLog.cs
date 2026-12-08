using System;
using System.IO;
using System.Text;
using UnityEngine;

namespace Rubickanov.Report
{
    /// <summary>
    /// The log as it is written, the player's folders turned into <c>~</c>, in a file of its own kept near its last
    /// <c>keep</c> bytes: a native crash carries it, read by the crash handler once the game can no longer write. Every
    /// line is handed to the system as it comes, so a crash loses none of it. Any thread.
    /// </summary>
    public sealed class CrashLog : IDisposable
    {
        private readonly object _gate = new();
        private readonly FileStream _file;
        private readonly int _keep;
        private readonly PathScrub _scrub;
        private bool _closed;

        private CrashLog(string path, FileStream file, int keep, PathScrub scrub)
        {
            Path = path;
            _file = file;
            _keep = Math.Max(1024, keep);
            _scrub = scrub ?? PathScrub.None;
        }

        /// <summary>The file.</summary>
        public string Path { get; }

        /// <summary>
        /// A new log at <paramref name="path"/> (one there is replaced); with <paramref name="listen"/>, every line of
        /// Unity's log from now on. Null when the file cannot be made.
        /// </summary>
        public static CrashLog Open(string path, int keep, PathScrub scrub, bool listen = true)
        {
            try
            {
                string folder = System.IO.Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(folder))
                {
                    Directory.CreateDirectory(folder);
                }

                // Others read it while it grows: the SDK, the crash handler.
                var file = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
                var log = new CrashLog(path, file, keep, scrub);
                if (listen)
                {
                    Application.logMessageReceivedThreaded += log.OnLog;
                }

                return log;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Adds <paramref name="text"/> as a line; past twice its keep, the file is cut to its last whole lines.</summary>
        public void Write(string text)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(_scrub.Apply(text ?? string.Empty).TrimEnd('\n') + "\n");
            lock (_gate)
            {
                if (_closed)
                {
                    return;
                }

                try
                {
                    _file.Seek(0, SeekOrigin.End);
                    _file.Write(bytes, 0, bytes.Length);
                    _file.Flush();
                    if (_file.Length > 2L * _keep)
                    {
                        Trim();
                    }
                }
                catch (IOException)
                {
                    // A full disk or a vanished folder: the crash goes without the line.
                }
            }
        }

        public void Dispose()
        {
            Application.logMessageReceivedThreaded -= OnLog;
            lock (_gate)
            {
                if (_closed)
                {
                    return;
                }

                _closed = true;
                _file.Dispose();
            }
        }

        private void OnLog(string condition, string stackTrace, LogType type)
        {
            bool trace = (type is LogType.Error or LogType.Exception or LogType.Assert) && !string.IsNullOrEmpty(stackTrace);
            Write(trace ? condition + "\n" + stackTrace : condition);
        }

        // The last keep bytes from the start of a line, written over the file.
        private void Trim()
        {
            long length = _file.Length;
            int take = (int)Math.Min(_keep, length);
            var tail = new byte[take];
            _file.Seek(length - take, SeekOrigin.Begin);
            int read = 0;
            while (read < take)
            {
                int got = _file.Read(tail, read, take - read);
                if (got <= 0)
                {
                    break;
                }

                read += got;
            }

            int start = Array.IndexOf(tail, (byte)'\n', 0, read) + 1;
            _file.SetLength(0);
            _file.Write(tail, start, read - start);
            _file.Flush();
        }
    }
}
