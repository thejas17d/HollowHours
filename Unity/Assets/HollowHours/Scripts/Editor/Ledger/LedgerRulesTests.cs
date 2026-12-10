// The Ledger — rules tests (Unity Test Framework, EditMode). The checks live in LedgerRulesSuite (pure C#) so the same suite
// also runs outside Unity: python -I tools/blender/build_ledger_rulestest.py
//
// Batch: Unity -batchmode -projectPath Unity -runTests -testPlatform EditMode
//        -testFilter HollowHours.EditorTools.LedgerRulesTests -testResults <xml> -logFile <log>
using System.Collections.Generic;
using HollowHours.Trials.Ledger;
using NUnit.Framework;
using UnityEngine;

namespace HollowHours.EditorTools
{
    public class LedgerRulesTests
    {
        [Test]
        public void FullRulesSuite()
        {
            var failures = new List<string>();
            int fails = LedgerRulesSuite.RunAll(m => { if (m.StartsWith("FAIL")) failures.Add(m); });
            Debug.Log($"[HH][ledger] rules suite: {fails} failures");
            Assert.AreEqual(0, fails, string.Join("\n", failures));
        }

        [Test]
        public void ExactLedgerOpens_AndBalancedLiePays()
        {
            var d = LedgerRules.NewDeal(1234, new List<string> { "A", "B", "C" }, new List<ulong> { 0, 1, 2 }, new LedgerVariant());
            for (int i = 0; i < d.Count; i++) d.P[i].Entry = d.Debt(i);
            var r0 = LedgerRules.Reckon(d);
            Assert.IsTrue(r0.Exact);
            Assert.AreEqual(0, LedgerRules.Settle(d, r0.Lines).Count);
            int give = System.Math.Min(2, d.Debt(1)); // over-declarer 0, under-declarer 1: the vault still opens
            d.P[0].Entry += give; d.P[1].Entry -= give;
            var r = LedgerRules.Reckon(d);
            Assert.IsTrue(r.Exact);
            var t = LedgerRules.Settle(d, r.Lines);
            Assert.AreEqual(1, t.Count);
            Assert.AreEqual(give, t[0].Days);
            Assert.AreEqual(0, t[0].To);
        }

        [Test]
        public void WrongTotalCollectsTheFurthestLine()
        {
            var d = LedgerRules.NewDeal(99, new List<string> { "A", "B", "C", "D" }, new List<ulong> { 0, 1, 2, 3 }, new LedgerVariant());
            for (int i = 0; i < d.Count; i++) d.P[i].Entry = d.Debt(i);
            d.P[2].Entry += 3; d.P[3].Entry += 1;
            var r = LedgerRules.Reckon(d);
            Assert.IsFalse(r.Exact);
            Assert.AreEqual(1, r.Direction);
            CollectionAssert.AreEquivalent(new[] { 2 }, r.Collected);
        }
    }
}
