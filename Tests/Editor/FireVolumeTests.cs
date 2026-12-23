using System;
using System.Collections.Generic;
using NUnit.Framework;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Pyre.Tests
{
    /// <summary>The burning gas itself, run on the GPU on a coarse grid with no scene round it.</summary>
    public class FireVolumeTests
    {
        private const float Frame = 1f / 60f;
        private static readonly FireBudget Small = new FireBudget { Cells = 32, Pressure = 12, Boxes = 3, Steps = 60, Fragments = 100, Lights = 4 };

        private GameObject _go;
        private FireVolume _volume;

        /// <summary>Solid where the test says so.</summary>
        private sealed class Solids : IFireSolids
        {
            public Func<Vector3, bool> Is;
            public int Version { get; set; } = 1;
            public void Fill(NativeArray<byte> cells, Vector3 origin, Vector3Int size, float cell)
            {
                for (var z = 0; z < size.z; z++)
                for (var y = 0; y < size.y; y++)
                for (var x = 0; x < size.x; x++)
                    cells[(z * size.y + y) * size.x + x] = Is(origin + new Vector3(x + 0.5f, y + 0.5f, z + 0.5f) * cell) ? (byte)255 : (byte)0;
            }
        }

        private sealed class Smoke : IFireSmoke
        {
            public readonly List<Vector3> At = new List<Vector3>();
            public float Rate;
            public void Emit(Vector3 position, float radius, Vector3 velocity, float densityPerSecond, float heat, Color colour)
            {
                At.Add(position);
                Rate += densityPerSecond;
            }
        }

        [SetUp]
        public void SetUp()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shaders on this machine");
            Fire.Solids = null;
            Fire.Smoke = null;
            Fire.WindSource = null;
            Fire.Budget = Small;
            FireVolume.Simulate = FireVolume.Draw = true;
            _go = new GameObject("Fire");
            _volume = _go.AddComponent<FireVolume>();
            _volume.Initialise();
        }

        [TearDown]
        public void TearDown()
        {
            if (_volume != null) _volume.Shutdown();
            Object.DestroyImmediate(_go);
            Fire.Solids = null;
            Fire.Smoke = null;
            Fire.Budget = FireBudget.High;
        }

        private void Run(float seconds, Action each = null, float frame = Frame)
        {
            var n = Mathf.RoundToInt(seconds / frame);
            for (var i = 0; i < n; i++)
            {
                each?.Invoke();
                _volume.Tick(frame);
                if (i % 8 == 7) AsyncGPUReadback.WaitAllRequests(); // (in a game the answers arrive by themselves a few frames later)
            }
        }

        private static Explosion Plain(float radius, uint seed = 7) 
        {
            var e = Explosion.Of(radius);
            e.Seed = seed;
            return e;
        }

        // ---------------------------------------------------------------- a blast

        [TestCase(0.6f)]
        [TestCase(1.5f)]
        [TestCase(3.4f)]
        public void ABlast_IsABallAtOnce_Swells_Rises_AndGoesOut(float radius)
        {
            Fire.Solids = new FlatGround(0f);
            Fire.Explode(Vector3.up * 0.2f, Plain(radius));
            Run(0.05f);
            var first = Fire.Measure();
            Assert.Greater(first.Flame, 0f, "it burns at once");
            Run(0.15f);
            var ball = Fire.Measure();
            Assert.Greater(ball.Flame, first.Flame * 1.3f, $"it swells ({first.Flame:0.00} to {ball.Flame:0.00} m3)");
            Assert.Greater(ball.Centre.y, first.Centre.y, "and climbs");
            Assert.Greater(ball.Dust, 0f, "with earth in it");
            Run(1.8f);
            var late = Fire.Measure();
            Assert.AreEqual(0f, late.Flame, "two seconds on it has burnt out");
            Assert.Greater(late.DustCentre.y, radius * 0.45f, "the cloud hangs over the place");
            Assert.AreEqual(0, first.Broken + ball.Broken + late.Broken, "every cell holds a number");
        }

        [Test]
        public void ABiggerRadius_IsABiggerBall()
        {
            var last = 0f;
            foreach (var radius in new[] { 0.6f, 1.2f, 2.4f })
            {
                _volume.Clear();
                Fire.Explode(Vector3.zero, Plain(radius));
                Run(0.2f);
                var m = Fire.Measure();
                var across = 0.5f * (m.Max.x - m.Min.x + m.Max.z - m.Min.z);
                Assert.Greater(across, radius * 1.2f, "about as wide as asked");
                Assert.Less(across, radius * 4.5f, "and no wider than twice that");
                Assert.Greater(across, last * 1.5f, $"radius {radius}: {across:0.0} m across, the one before {last:0.0}");
                last = across;
            }
        }

        [TestCase(1f, 0f, 0f)]
        [TestCase(0f, 1f, 0f)]
        [TestCase(-0.7f, 0f, 0.7f)]
        public void AShapedCharge_ThrowsItsFireAlongItsAxis(float x, float y, float z)
        {
            var axis = new Vector3(x, y, z).normalized;
            float Along(float jet)
            {
                _volume.Clear();
                var e = Plain(1.5f);
                e.Axis = axis;
                e.Jet = jet;
                Fire.Explode(Vector3.zero, e);
                Run(0.15f);
                return Vector3.Dot(Fire.Measure().Centre, axis);
            }

            float ball = Along(0f), jet = Along(1f);
            Assert.Greater(jet, ball + 0.8f, $"jet {jet:0.00} m along the axis, ball {ball:0.00}");
        }

        [TestCase(0f)]
        [TestCase(0.9f)]
        [TestCase(-1.3f)]
        public void TheGround_StopsIt(float height)
        {
            Fire.Solids = new FlatGround(height);
            Fire.Explode(Vector3.up * (height + 0.3f), Plain(1.5f));
            for (var i = 0; i < 6; i++)
            {
                Run(0.1f);
                var m = Fire.Measure();
                var cell = Plain(1.5f).BoxSize / Small.Cells;
                if (m.Flame > 0f) Assert.Greater(m.Min.y, height - cell, "no flame under the ground");
            }
        }

        [Test]
        public void GroundThatOpens_LetsTheFireIn()
        {
            var ground = new Solids { Is = p => p.y < 0f };
            Fire.Solids = ground;
            void Feed() => Fire.Jet(new Vector3(0f, 1.5f, 0f), Vector3.down, 3f);
            Run(0.6f, Feed);
            var shut = Fire.Measure().Min.y;
            ground.Is = p => p.y < -1f;
            ground.Version++;
            Run(0.6f, Feed);
            Assert.Less(Fire.Measure().Min.y, shut - 0.4f, "it burns down in the pit now");
        }

        [Test]
        public void WithNothingToBurn_ThereIsLight_ButNoFire()
        {
            var e = Plain(0f); // (what a game asks for under water)
            e.LightIntensity = 5f;
            Fire.Explode(Vector3.zero, e);
            Run(0.05f);
            Assert.AreEqual(1, Fire.LightsOn);
            Assert.AreEqual(0f, Fire.Measure().Flame);
            Assert.AreEqual(0, _volume.StepsDone);
        }

        // ---------------------------------------------------------------- the same whatever the frame rate

        [Test]
        public void ABlast_IsTheSame_AtAnyFrameRate()
        {
            FireMeasure At(float rate)
            {
                _volume.Clear();
                Fire.Explode(Vector3.zero, Plain(1.5f));
                Run(0.25f, null, 1f / rate);
                return Fire.Measure();
            }

            var usual = At(60f);
            foreach (var rate in new[] { 24f, 120f, 240f })
            {
                var m = At(rate);
                Assert.AreEqual(usual.Flame, m.Flame, usual.Flame * 0.02f, $"{rate} frames a second");
                Assert.AreEqual(usual.Dust, m.Dust, usual.Dust * 0.02f);
                Assert.Less(Vector3.Distance(usual.Centre, m.Centre), 0.05f);
            }
        }

        [Test]
        public void TheSameSeed_IsTheSameBlast_AnotherIsNot()
        {
            FireMeasure Of(uint seed)
            {
                _volume.Clear();
                Fire.Explode(Vector3.zero, Plain(1.5f, seed));
                Run(0.25f);
                return Fire.Measure();
            }

            foreach (var seed in new[] { 3u, 40u, 512u })
            {
                FireMeasure a = Of(seed), b = Of(seed), c = Of(seed + 1);
                Assert.AreEqual(a.Flame, b.Flame, a.Flame * 0.002f);
                Assert.Less(Vector3.Distance(a.Centre, b.Centre) + Vector3.Distance(a.DustCentre, b.DustCentre), 0.01f); // (where two trails cross, the GPU takes either)
                Assert.Greater(Vector3.Distance(a.Centre, c.Centre) + Vector3.Distance(a.DustCentre, c.DustCentre) + Mathf.Abs(a.Flame - c.Flame) / a.Flame, 0.02f, "another seed is another blast");
            }
        }

        // ---------------------------------------------------------------- a jet

        [Test]
        public void AJet_ReachesOut_AndAWallStopsIt([Values(1.5f, 2.2f, 3f)] float wall)
        {
            void Feed() => Fire.Jet(Vector3.up, Vector3.right, 4f);
            Run(0.8f, Feed);
            var open = Fire.Measure();
            Assert.Greater(open.Max.x, 2.4f, "in the open it reaches out");
            _volume.Clear();
            Fire.Solids = new Solids { Is = p => p.x > wall };
            Run(0.8f, Feed);
            var stopped = Fire.Measure();
            Assert.Greater(stopped.Flame, 0f);
            Assert.Less(stopped.Max.x, wall + 0.25f, "it does not go through the wall");
            Assert.Greater(stopped.Max.x, Mathf.Min(wall - 0.5f, 2f), "but gets to it");
        }

        [Test]
        public void AJet_TurnedAway_TakesItsFireAlong_AndStopsWhenLetGo()
        {
            var way = Vector3.right;
            Run(0.5f, () => Fire.Jet(Vector3.zero, way, 4f));
            Assert.Greater(Fire.Measure().Centre.x, 0.5f);
            for (var a = 0f; a < 180f; a += 6f)
            {
                way = Quaternion.Euler(0f, a, 0f) * Vector3.right;
                Run(Frame, () => Fire.Jet(Vector3.zero, way, 4f));
            }

            Run(0.6f, () => Fire.Jet(Vector3.zero, way, 4f));
            var m = Fire.Measure();
            Assert.Less(m.Centre.x, -0.5f, "it burns where it is aimed now");
            Assert.AreEqual(1, _volume.ActiveBoxes, "in the one box, that went along");
            Run(1.6f);
            Assert.AreEqual(0f, Fire.Measure().Flame, "let go, it is out");
        }

        // ---------------------------------------------------------------- burning ground

        private static void Patch(Vector3 middle, int side)
        {
            for (var z = 0; z < side; z++)
            for (var x = 0; x < side; x++)
                Fire.Burn(middle + new Vector3(x - (side - 1) * 0.5f, 0f, z - (side - 1) * 0.5f) * 0.5f);
        }

        [TestCase(0f)]
        [TestCase(2f)]
        [TestCase(-3f)]
        public void BurningGround_SendsUpFlames_WhereItBurns(float height)
        {
            var middle = new Vector3(4f, height, -2f);
            Fire.Solids = new FlatGround(height);
            Run(1.2f, () => Patch(middle, 4));
            var m = Fire.Measure();
            Assert.Greater(m.Flame, 0.02f);
            Assert.Less(new Vector2(m.Centre.x - middle.x, m.Centre.z - middle.z).magnitude, 0.6f, "over the patch");
            Assert.Greater(m.Max.y, height + 0.35f, "tongues, not a glow on the floor");
            Assert.Greater(m.Min.y, height - 0.2f);
            Run(2f);
            Assert.AreEqual(0f, Fire.Measure().Flame, "no longer fed, it is out");
        }

        [Test]
        public void AFireThatSpreads_KeepsBurning_InABoxThatGrows()
        {
            Run(0.6f, () => Patch(Vector3.zero, 3));
            var small = Fire.Measure();
            Assert.AreEqual(1, _volume.ActiveBoxes);
            for (var side = 4; side <= 16; side += 2) Run(0.2f, () => Patch(Vector3.zero, side));
            var big = Fire.Measure();
            Assert.Greater(big.Max.x - big.Min.x, (small.Max.x - small.Min.x) * 2f, "it burns over the whole of it");
            Assert.AreEqual(1, _volume.ActiveBoxes, "one fire, one box");
        }

        [Test]
        public void TwoFiresFarApart_BothBurn()
        {
            Run(1f, () =>
            {
                Patch(new Vector3(-20f, 0f, 0f), 3);
            });
            Run(1f, () =>
            {
                Patch(new Vector3(-20f, 0f, 0f), 3);
                Patch(new Vector3(20f, 0f, 0f), 3);
            });
            var m = Fire.Measure();
            Assert.AreEqual(2, _volume.ActiveBoxes);
            Assert.Less(m.Min.x, -18f);
            Assert.Greater(m.Max.x, 18f);
        }

        /// <summary>Hot gas is light: flames stand up off what burns, and a blast's cloud goes on climbing after its fire is out.</summary>
        [TestCase(1)]
        [TestCase(2)]
        [TestCase(3)]
        public void HeatRises_FlamesStandUp(int side)
        {
            Fire.Solids = new FlatGround(0f);
            Run(1.5f, () => Patch(Vector3.zero, side));
            Assert.Greater(Fire.Measure().Centre.y, 0.34f, "the middle of the flames is well off the ground");
        }

        [Test]
        public void HeatRises_ABlastsCloudClimbs()
        {
            Fire.Solids = new FlatGround(0f);
            var e = Plain(1.5f);
            e.Fragments = 0;
            Fire.Explode(Vector3.up * 0.2f, e);
            Run(0.4f);
            var low = Fire.Measure().DustCentre.y;
            Run(1.2f);
            Assert.Greater(Fire.Measure().DustCentre.y, low + 0.2f);
        }

        // ---------------------------------------------------------------- what it costs

        [Test]
        public void AChainOfBlasts_StaysWithinTheBudget_AndAllGoesOut()
        {
            for (var k = 0; k < 10; k++)
            {
                Fire.Explode(new Vector3(k * 2.5f, 0f, 0f), Plain(1.9f, (uint)k + 1));
                Run(0.1f);
                Assert.LessOrEqual(_volume.ActiveBoxes, Small.Boxes);
                Assert.LessOrEqual(Fire.LightsOn, Small.Lights);
                Assert.LessOrEqual(_volume.FragmentsInTheAir, Small.Fragments * Small.Boxes);
                Assert.Greater(Fire.LightsOn, 0);
            }

            Assert.Greater(Fire.Measure().Max.x, 20f, "the last one burns where it went off");
            Run(9.5f, null, 1f / 30f);
            Assert.AreEqual(0, _volume.ActiveBoxes);
            Assert.AreEqual(0, Fire.LightsOn);
        }

        [Test]
        public void WithNothingBurning_NothingIsComputed()
        {
            Run(0.5f);
            Assert.AreEqual(0, _volume.StepsDone, "never lit");
            Assert.IsFalse(_volume.Visible);
            Fire.Explode(Vector3.zero, Plain(0.5f));
            Run(FireBox.BlastSeconds + 0.1f);
            Assert.IsFalse(Fire.Burning);
            Assert.IsFalse(_volume.Visible, "nothing to draw");
            var done = _volume.StepsDone;
            Assert.Greater(done, 0);
            Assert.Less(done, FireBox.BlastSeconds * 60f * 0.9f, "it notices that all has cleared, and stops early");
            Run(1f);
            Assert.AreEqual(done, _volume.StepsDone, "burnt out: not a step more");
        }

        [Test]
        public void APausedGame_HoldsItsFireStill()
        {
            Fire.Explode(Vector3.zero, Plain(1.5f));
            Run(0.15f);
            var before = Fire.Measure();
            var steps = _volume.StepsDone;
            for (var i = 0; i < 20; i++) _volume.Tick(0f);
            Assert.AreEqual(steps, _volume.StepsDone);
            Assert.AreEqual(before.Flame, Fire.Measure().Flame);
            Assert.Greater(Fire.LightsOn, 0, "its light too");
        }

        [Test]
        public void AChangedBudget_IsTaken_AndFireStillBurns()
        {
            foreach (var cells in new[] { 24, 40, 32 })
            {
                var b = Small;
                b.Cells = cells;
                Fire.Budget = b;
                Fire.Explode(Vector3.zero, Plain(1.5f));
                Run(0.15f);
                Assert.Greater(Fire.Measure().Flame, 0.3f, $"{cells} cells");
            }
        }

        // ---------------------------------------------------------------- its smoke

        [Test]
        public void ItsSmoke_IsHandedOn_WhileItBurns()
        {
            var e = Plain(1.5f);
            Fire.Explode(Vector3.zero, e);
            Run(0.1f); // (nobody to take the smoke: the fire burns all the same)
            Assert.Greater(Fire.Measure().Flame, 0f);

            _volume.Clear();
            var smoke = new Smoke();
            Fire.Smoke = smoke;
            Fire.Explode(new Vector3(5f, 0f, 0f), e);
            Run(e.SmokeSeconds + 0.5f);
            Assert.AreEqual(e.SmokeSeconds, smoke.At.Count * Frame, 0.05f, "for as long as it was told to");
            Assert.Greater(smoke.At[^1].y, smoke.At[0].y, "from where the ball has climbed to");
            Assert.AreEqual(5f, smoke.At[0].x, 0.5f);

            smoke.At.Clear();
            Run(0.3f, () => Fire.Burn(Vector3.zero));
            Assert.AreEqual(0, smoke.At.Count, "ground that burns clean");
            Run(0.3f, () => Fire.Burn(Vector3.zero, 0.4f, 1f, 2f));
            Assert.Greater(smoke.At.Count, 10, "and ground that smokes");
        }
    }
}
