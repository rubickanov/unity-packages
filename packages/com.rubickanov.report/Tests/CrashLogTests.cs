using System.IO;
using NUnit.Framework;

namespace Rubickanov.Report.Tests
{
    public class CrashLogTests
    {
        [Test]
        public void Write_PastTwiceTheKeep_CutToItsLastWholeLines_Scrubbed()
        {
            string path = Path.Combine(Path.GetTempPath(), $"crashlog-{System.Guid.NewGuid():N}", "log.txt");
            CrashLog log = CrashLog.Open(path, 1024, new PathScrub("/home/alex"), listen: false);
            try
            {
                for (int i = 0; i < 200; i++)
                {
                    log.Write($"line {i:000} at /home/alex/save");
                }

                // Others read it while it is open, as the crash handler does.
                string text;
                using (var read = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(read))
                {
                    text = reader.ReadToEnd();
                }

                Assert.LessOrEqual(text.Length, 2 * 1024);
                StringAssert.StartsWith("line ", text);
                StringAssert.EndsWith("line 199 at ~/save\n", text);
                StringAssert.DoesNotContain("/home/alex", text);
            }
            finally
            {
                log.Dispose();
                Directory.Delete(Path.GetDirectoryName(path), true);
            }
        }
    }
}
