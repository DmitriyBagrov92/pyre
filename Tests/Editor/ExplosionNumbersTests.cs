using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace Pyre.Tests
{
    /// <summary>What needs no GPU: an explosion's numbers, its fragments, the budget.</summary>
    public class ExplosionNumbersTests
    {
        [TestCase(0.3f)]
        [TestCase(1.5f)]
        [TestCase(4f)]
        public void TheLight_IsHardestAtTheFlash_DiesAway_AndIsOutInTheEnd(float radius)
        {
            var e = Explosion.Of(radius);
            var last = float.MaxValue;
            for (var t = 0f; t < e.LightSeconds; t += 0.02f)
            {
                var now = e.LightAt(t);
                Assert.Less(now, last, $"dimmer at {t:0.00} s than before");
                Assert.Greater(now, 0f);
                last = now;
            }

            Assert.AreEqual(0f, e.LightAt(e.LightSeconds + 0.001f));
            Assert.AreEqual(0f, e.LightAt(-0.1f), "and not before it goes off");
            Assert.Greater(e.LightAt(0f), 2f * e.LightAt(0.15f), "a flash, not a lamp");
        }

        [TestCase(0.5f, 0f)]
        [TestCase(1.9f, 0f)]
        [TestCase(1.9f, 1f)]
        public void TheBox_HoldsTheCharge_AndTheBallAtItsWidest(float radius, float jet)
        {
            var e = Explosion.Of(radius);
            e.Jet = jet;
            var at = new Vector3(3f, 7f, -2f);
            var box = new Bounds(e.BoxCentre(at), Vector3.one * e.BoxSize);
            Assert.IsTrue(box.Contains(at), "the charge");
            foreach (var d in new[] { Vector3.left, Vector3.right, Vector3.forward, Vector3.back, Vector3.up })
                Assert.IsTrue(box.Contains(at + Vector3.up * (radius * 0.45f) + d * (radius * 1.4f)), $"the ball towards {d}");
        }

        private static List<Vector3> Fly(uint seed, float dt, float seconds, out Fragments f, float jet = 0f, Vector3 axis = default)
        {
            f = new Fragments(64);
            var random = new FireRandom(seed);
            f.Throw(Vector3.zero, 1f, 60, axis == default ? Vector3.up : axis, jet, ref random);
            var ends = new List<Vector3>();
            for (var t = 0f; t < seconds - dt * 0.5f; t += dt)
            {
                ends.Clear();
                var n = f.Step(dt);
                for (var i = 0; i < n; i++) ends.Add(f.Trails[i].To);
            }

            return ends;
        }

        [TestCase(1u)]
        [TestCase(77u)]
        [TestCase(123456u)]
        public void Fragments_FlyApart_AreGoneInTheEnd_AndTheSameSeedThrowsThemTheSame(uint seed)
        {
            var a = Fly(seed, 1f / 60f, 0.3f, out var f);
            var b = Fly(seed, 1f / 60f, 0.3f, out _);
            CollectionAssert.AreEqual(a, b, "the same seed");
            CollectionAssert.AreNotEqual(a, Fly(seed + 1, 1f / 60f, 0.3f, out _), "another seed");
            Assert.AreEqual(60, a.Count);
            var far = 0f;
            foreach (var p in a) far = Mathf.Max(far, p.magnitude);
            Assert.Greater(far, 2f, "they outrun a ball of one metre");
            Assert.Less(far, 12f, "and do not leave for the horizon");
            for (var i = 0; i < 90; i++) f.Step(1f / 60f);
            Assert.AreEqual(0, f.Count, "none is left after a second and a half");
        }

        [Test]
        public void Fragments_OfAJet_GoItsWay([Values(0, 1, 2)] int which)
        {
            var axis = new[] { Vector3.up, Vector3.right, new Vector3(-1f, 1f, 0f).normalized }[which];
            float Along(float jet)
            {
                var sum = 0f;
                foreach (var p in Fly(5u, 1f / 60f, 0.2f, out _, jet, axis)) sum += Vector3.Dot(p, axis);
                return sum;
            }

            Assert.Greater(Along(1f), Along(0f) + 4f);
        }

        [Test]
        public void Fragments_NeverExceedTheirNumber()
        {
            var f = new Fragments(40);
            var random = new FireRandom(3);
            for (var i = 0; i < 5; i++) f.Throw(Vector3.zero, 1f, 30, Vector3.up, 0f, ref random);
            Assert.AreEqual(40, f.Count);
            Assert.AreEqual(40, f.Step(1f / 60f));
        }

        [Test]
        public void TheBudget_IsMadeFit_AndEachLevelCostsLess()
        {
            var odd = new FireBudget { Cells = 45, Pressure = 0, Boxes = 0, Steps = 1, Fragments = 0, Lights = -2 }.Sane();
            Assert.AreEqual(44, odd.Cells, "whole groups of four");
            Assert.Greater(odd.Pressure, 0);
            Assert.AreEqual(1, odd.Boxes);
            Assert.AreEqual(0, odd.Lights);
            Assert.AreEqual(FireBudget.High, FireBudget.High.Sane());
            Assert.AreEqual(FireBudget.Medium, FireBudget.Medium.Sane());
            Assert.AreEqual(FireBudget.Low, FireBudget.Low.Sane());
            Assert.Less(FireBudget.Medium.Bytes, FireBudget.High.Bytes * 0.6f);
            Assert.Less(FireBudget.Low.Bytes, FireBudget.Medium.Bytes * 0.6f);
        }
    }
}
