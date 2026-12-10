using NUnit.Framework;
using UnityEngine;

namespace HollowHours.EditorTools
{
    /// <summary>Unity Test Runner wrapper of the Vending puzzle suite (same checks as python -I tools/vending_puzzle_test.py).</summary>
    public class VendingPuzzleTests
    {
        [Test]
        public void GeneratorIsValidUniqueFairAndDeterministic()
        {
            var r = VendingPuzzleChecks.RunAll(300);
            Debug.Log("[Vending] puzzle suite\n" + r.Log);
            Assert.IsTrue(r.Ok, string.Join("\n", r.Failures));
        }
    }
}
