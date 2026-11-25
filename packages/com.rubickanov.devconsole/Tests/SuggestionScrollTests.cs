using NUnit.Framework;

namespace Rubickanov.DevConsole.Tests
{
    [TestFixture]
    public class SuggestionScrollTests
    {
        [Test]
        public void Follow_SelectionPastTheLastRow_MovesTheWindowOneRow()
        {
            Assert.AreEqual(1, SuggestionScroll.Follow(0, 10, 45, 10));
        }

        [Test]
        public void Follow_SelectionInView_KeepsTheWindow()
        {
            Assert.AreEqual(5, SuggestionScroll.Follow(5, 9, 45, 10));
        }

        [Test]
        public void Follow_WrapToFirstAndLast_ShowsTheEnds()
        {
            Assert.AreEqual(0, SuggestionScroll.Follow(35, 0, 45, 10));
            Assert.AreEqual(35, SuggestionScroll.Follow(0, 44, 45, 10));
        }

        [Test]
        public void Clamp_PastTheEndOrShortList_StaysInside()
        {
            Assert.AreEqual(35, SuggestionScroll.Clamp(40, 45, 10));
            Assert.AreEqual(0, SuggestionScroll.Clamp(3, 6, 10));
        }
    }
}
