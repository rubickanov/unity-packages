using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Rubickanov.Log.Tests
{
    [TestFixture]
    public class LogChannelTests
    {
        // Каналы живут до конца сессии, поэтому каждому тесту — свой.
        private static LogChannel NewChannel() => LogChannel.Get($"Test{Guid.NewGuid():N}");

        [Test]
        public void Get_SameNameInOtherCase_ReturnsSameChannel()
        {
            LogChannel course = NewChannel();

            LogChannel again = LogChannel.Get(course.Name.ToUpperInvariant());

            Assert.AreSame(course, again);
            CollectionAssert.Contains(LogChannel.All, course);
        }

        [TestCase(LogLevel.Verbose, LogLevel.Verbose, true)]
        [TestCase(LogLevel.Info, LogLevel.Verbose, false)]
        [TestCase(LogLevel.Info, LogLevel.Error, true)]
        [TestCase(LogLevel.Off, LogLevel.Error, false)]
        public void Writes_ChannelLevel_WritesItsLevelAndAbove(LogLevel channelLevel, LogLevel messageLevel, bool expected)
        {
            LogChannel course = NewChannel();
            course.Level = channelLevel;

            Assert.AreEqual(expected, course.Writes(messageLevel));
        }

        [Test]
        public void Level_Changed_RaisesLevelChangedOnce()
        {
            LogChannel course = NewChannel();
            course.Level = LogLevel.Info;
            int raised = 0;
            course.LevelChanged += _ => raised++;

            course.Level = LogLevel.Warn;
            course.Level = LogLevel.Warn;

            Assert.AreEqual(1, raised);
        }

        [Test]
        public void Info_ChannelSilent_SkipsInterpolationHoles()
        {
            LogChannel course = NewChannel();
            course.Level = LogLevel.Warn;
            int evaluated = 0;

            course.Info($"Checkpoint {++evaluated}");

            Assert.AreEqual(0, evaluated);
        }

        [Test]
        public void Info_ChannelWrites_FormatsNumbersInvariantly()
        {
            LogChannel course = NewChannel();
            CultureInfo previous = CultureInfo.CurrentCulture;
            CultureInfo.CurrentCulture = new CultureInfo("ru-RU");
            LogAssert.Expect(LogType.Log, new Regex(Regex.Escape(course.Name) + @".*Run time 12\.5s"));

            try
            {
                course.Info($"Run time {12.5f:F1}s");
            }
            finally
            {
                CultureInfo.CurrentCulture = previous;
            }
        }

        [Test]
        public void Info_DestroyedObjectInHole_WritesNull()
        {
            LogChannel course = NewChannel();
            var checkpoint = new GameObject("Checkpoint");
            Object.DestroyImmediate(checkpoint);
            LogAssert.Expect(LogType.Log, new Regex("Reached null"));

            course.Info($"Reached {checkpoint}");
        }

        [Test]
        public void Info_ScopeSet_WritesScopeBeforeMessage()
        {
            LogChannel course = NewChannel();
            LogAssert.Expect(LogType.Log, new Regex(Regex.Escape(course.Name) + @".*\[Client 2\] Reached the finish"));
            LogChannel.Scope = "Client 2";

            try
            {
                course.Info("Reached the finish");
            }
            finally
            {
                LogChannel.Scope = null;
            }
        }

        [Test]
        public void Warn_ChannelWrites_LogsWarning()
        {
            LogChannel course = NewChannel();
            LogAssert.Expect(LogType.Warning, new Regex("Player fell out of the course"));

            course.Warn("Player fell out of the course");
        }

        [Test]
        public void Warn_ChannelOff_SkipsInterpolationHoles()
        {
            LogChannel course = NewChannel();
            course.Level = LogLevel.Off;
            int evaluated = 0;

            course.Warn($"Checkpoint {++evaluated}");

            Assert.AreEqual(0, evaluated);
        }

        [Test]
        public void Error_ChannelOff_SkipsInterpolationHoles()
        {
            LogChannel course = NewChannel();
            course.Level = LogLevel.Off;
            int evaluated = 0;

            course.Error($"Checkpoint {++evaluated}");

            Assert.AreEqual(0, evaluated);
        }

        [Test]
        public void Warn_ChannelWrites_FormatsNumbersInvariantly()
        {
            LogChannel course = NewChannel();
            LogAssert.Expect(LogType.Warning, new Regex(Regex.Escape(course.Name) + @".*Run time 12\.5s"));

            WithCulture("de-DE", () => course.Warn($"Run time {12.5f:F1}s"));
        }

        [Test]
        public void Error_ChannelWrites_FormatsNumbersInvariantly()
        {
            LogChannel course = NewChannel();
            LogAssert.Expect(LogType.Error, new Regex(Regex.Escape(course.Name) + @".*Run time 12\.5s"));

            WithCulture("de-DE", () => course.Error($"Run time {12.5f:F1}s"));
        }

        [Test]
        public void Error_ChannelWrites_LogsError()
        {
            LogChannel course = NewChannel();
            LogAssert.Expect(LogType.Error, new Regex("Finish line not found"));

            course.Error("Finish line not found");
        }

        [Test]
        public void Exception_ChannelWrites_InfoLineWithChannelTagScopeAndType()
        {
            LogChannel course = NewChannel();
            LogAssert.Expect(LogType.Log,
                new Regex(Regex.Escape(course.Name) + @".*\[Host\] InvalidOperationException: Piston stuck"));
            LogAssert.Expect(LogType.Exception, new Regex(@"InvalidOperationException: Piston stuck"));
            LogChannel.Scope = "Host";

            try
            {
                course.Exception(new InvalidOperationException("Piston stuck"));
            }
            finally
            {
                LogChannel.Scope = null;
            }
        }

        [Test]
        public void Exception_ChannelOff_StillWrites()
        {
            LogChannel course = NewChannel();
            course.Level = LogLevel.Off;
            LogAssert.Expect(LogType.Log, new Regex(Regex.Escape(course.Name) + @".*Piston stuck"));
            LogAssert.Expect(LogType.Exception, new Regex(@"Piston stuck"));

            course.Exception(new InvalidOperationException("Piston stuck"));
        }

        [Test]
        public void Exception_ThrownException_ReachesLoggerAsObjectWithItsStackTrace()
        {
            LogChannel course = NewChannel();
            var handler = new CatchingHandler(Debug.unityLogger.logHandler);
            Debug.unityLogger.logHandler = handler;
            try
            {
                course.Exception(Throw());
            }
            finally
            {
                Debug.unityLogger.logHandler = handler.Inner;
            }

            Assert.IsInstanceOf<InvalidOperationException>(handler.Caught);
            StringAssert.Contains(nameof(Throw), handler.Caught.StackTrace);
            // The channel's line carries no stack trace of its own: one line, type and message.
            Assert.AreEqual(1, handler.Lines.Count);
            StringAssert.Contains("InvalidOperationException: Piston stuck", handler.Lines[0]);
            StringAssert.DoesNotContain(nameof(Throw), handler.Lines[0]);
        }

        [Test]
        public void All_ChannelsCreatedWhileEnumerating_DoesNotThrow()
        {
            Task creator = Task.Run(() =>
            {
                for (int i = 0; i < 2000; i++)
                {
                    NewChannel();
                }
            });

            Assert.DoesNotThrow(() =>
            {
                while (!creator.IsCompleted)
                {
                    foreach (LogChannel _ in LogChannel.All)
                    {
                    }
                }
            });
            creator.Wait();
        }

        [Test]
        public void Info_FirstLineFromWorkerThread_DoesNotThrow()
        {
            LogChannel course = NewChannel();

            Task worker = Task.Run(() => course.Info($"from a worker"));

            Assert.DoesNotThrow(() => worker.Wait());
        }

        [Test]
        public void LevelFor_ChannelNotNamed_FallsBackToStar()
        {
            var levels = new Dictionary<string, LogLevel>(StringComparer.OrdinalIgnoreCase);
            LogSettings.Parse("Course=Verbose,*=Warn", levels);

            Assert.AreEqual(LogLevel.Verbose, LogSettings.LevelFor("course", levels));
            Assert.AreEqual(LogLevel.Warn, LogSettings.LevelFor("UI", levels));
        }

        [Test]
        public void LevelFor_NoStarAndNotNamed_IsInfo()
        {
            var levels = new Dictionary<string, LogLevel> { ["Course"] = LogLevel.Verbose };

            Assert.AreEqual(LogLevel.Info, LogSettings.LevelFor("UI", levels));
        }

        [Test]
        public void ResetLevels_LevelAndScopeChangedInCode_RestoresThem()
        {
            LogChannel course = NewChannel();
            LogLevel fromCommandLine = course.Level;
            course.Level = fromCommandLine == LogLevel.Error ? LogLevel.Warn : LogLevel.Error;
            LogChannel.Scope = "Host";

            try
            {
                LogChannel.ResetLevels();

                Assert.AreEqual(fromCommandLine, course.Level);
                Assert.IsNull(LogChannel.Scope);
            }
            finally
            {
                LogChannel.Scope = null;
            }
        }

        [Test]
        public void PlayerLine_ChannelAndScope_HasTimeFrameLetterNameAndScope()
        {
            var time = new DateTime(2026, 10, 2, 14, 3, 9, 7);

            string line = LogWriter.PlayerLine(time, "42", "Course", LogLevel.Warn, "Host", "Piston stuck");

            Assert.AreEqual("14:03:09.007 f42     W Course     [Host] Piston stuck", line);
        }

        [Test]
        public void PlayerLine_NoScopeAndLongName_HasNoBracketsAndKeepsNameApartFromMessage()
        {
            var time = new DateTime(2026, 10, 2, 14, 3, 9, 7);

            string line = LogWriter.PlayerLine(time, "-", "Matchmaking-Service", LogLevel.Verbose, null, "Joined");

            Assert.AreEqual("14:03:09.007 f-      V Matchmaking-Service Joined", line);
        }

        [Test]
        public void PlayerLine_NameAsWideAsTheColumn_KeepsASpaceBeforeMessage()
        {
            var time = new DateTime(2026, 10, 2, 14, 3, 9, 7);

            string line = LogWriter.PlayerLine(time, "-", "Elevenchars", LogLevel.Info, null, "Up");

            Assert.AreEqual("14:03:09.007 f-      I Elevenchars Up", line);
        }

        // Takes what reaches Unity's logger, as a crash reporter's handler would.
        private sealed class CatchingHandler : ILogHandler
        {
            public CatchingHandler(ILogHandler inner) => Inner = inner;

            public ILogHandler Inner { get; }

            public Exception Caught { get; private set; }

            public List<string> Lines { get; } = new();

            public void LogFormat(LogType logType, Object context, string format, params object[] args) =>
                Lines.Add(string.Format(format, args));

            public void LogException(Exception exception, Object context) => Caught = exception;
        }

        private static Exception Throw()
        {
            try
            {
                throw new InvalidOperationException("Piston stuck");
            }
            catch (Exception exception)
            {
                return exception;
            }
        }

        private static void WithCulture(string name, Action action)
        {
            CultureInfo previous = CultureInfo.CurrentCulture;
            CultureInfo.CurrentCulture = new CultureInfo(name);
            try
            {
                action();
            }
            finally
            {
                CultureInfo.CurrentCulture = previous;
            }
        }

        [Test]
        public void Parse_PairsWithSpacesAndCase_ReadsLevels()
        {
            var levels = new Dictionary<string, LogLevel>(StringComparer.OrdinalIgnoreCase);

            LogSettings.Parse("Course = verbose, *=Warn,UI=Off", levels);

            Assert.AreEqual(LogLevel.Verbose, levels["course"]);
            Assert.AreEqual(LogLevel.Warn, levels["*"]);
            Assert.AreEqual(LogLevel.Off, levels["UI"]);
        }

        [Test]
        public void Parse_MalformedPairs_SkipsThem()
        {
            var levels = new Dictionary<string, LogLevel>();

            LogSettings.Parse("Course,UI=Loud,Audio=Error=Warn,,Net=Error", levels);

            Assert.AreEqual(1, levels.Count);
            Assert.AreEqual(LogLevel.Error, levels["Net"]);
        }
    }
}
