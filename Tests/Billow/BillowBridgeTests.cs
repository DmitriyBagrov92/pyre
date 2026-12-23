using NUnit.Framework;
using Pyre.Bridge;
using Unity.Collections;
using UnityEngine;

namespace Pyre.Tests
{
    /// <summary>With Billow installed: the fire's smoke is Billow's, over the same ground, in the same wind.</summary>
    public class BillowBridgeTests
    {
        private sealed class Floor : Billow.ISmokeSolids
        {
            public byte Of;
            public int Version { get; set; }
            public void Fill(NativeArray<byte> cells, Vector3 origin, Vector3Int size, float cell)
            {
                for (var i = 0; i < cells.Length; i++) cells[i] = Of;
            }
        }

        [SetUp]
        [TearDown]
        public void Clean()
        {
            Fire.Solids = null;
            Fire.Smoke = null;
            Fire.WindSource = null;
            Billow.SmokeVolume.Solids = null;
            Billow.BillowWind.Set(Vector3.zero);
        }

        [Test]
        public void TheFire_TakesBillowsGroundAndWind()
        {
            BillowBridge.Connect();
            Billow.BillowWind.Set(new Vector3(2f, 0f, 1f));
            Assert.AreEqual(new Vector3(2f, 0f, 1f), Fire.Wind);

            using var cells = new NativeArray<byte>(8, Allocator.Temp);
            var none = Fire.Solids.Version;
            Fire.Solids.Fill(cells, Vector3.zero, Vector3Int.one * 2, 1f);
            Assert.AreEqual(0, cells[0], "no ground told: air");
            var floor = new Floor { Of = 255, Version = none };
            Billow.SmokeVolume.Solids = floor;
            var told = Fire.Solids.Version;
            Assert.AreNotEqual(none, told, "another ground is another version, whatever its own number");
            Fire.Solids.Fill(cells, Vector3.zero, Vector3Int.one * 2, 1f);
            Assert.AreEqual(255, cells[0]);
            floor.Version++;
            Assert.AreNotEqual(told, Fire.Solids.Version);
        }

        [Test]
        public void AGamesOwnSmokeAndGround_AreLeftAlone()
        {
            var ground = new FlatGround(0f);
            Fire.Solids = ground;
            BillowBridge.Connect();
            Assert.AreSame(ground, Fire.Solids);
            Assert.IsInstanceOf<BillowBridge>(Fire.Smoke);
        }
    }
}
