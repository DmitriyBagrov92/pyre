using Unity.Collections;
using UnityEngine;

namespace Pyre.Bridge
{
    /// <summary>
    /// Compiled only when Billow is installed: fire hands its smoke to Billow's gas, burns over the same ground and is
    /// blown by the same wind. A game that set its own <see cref="Fire.Smoke"/> or <see cref="Fire.Solids"/> keeps them.
    /// </summary>
    public sealed class BillowBridge : IFireSmoke, IFireSolids
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        public static void Connect()
        {
            var bridge = new BillowBridge();
            Fire.Smoke ??= bridge;
            Fire.Solids ??= bridge;
            Fire.WindSource ??= () => Billow.BillowWind.Velocity;
        }

        public void Emit(Vector3 position, float radius, Vector3 velocity, float densityPerSecond, float heat, Color colour) =>
            Billow.Smoke.Emit(position, radius, velocity, densityPerSecond, heat, colour);

        // ---- the ground, as Billow was told it

        private Billow.ISmokeSolids _last;
        private int _changes;

        public int Version
        {
            get
            {
                var now = Billow.SmokeVolume.Solids;
                if (!ReferenceEquals(now, _last))
                {
                    _last = now;
                    _changes += 1 << 20; // another world: never the same number as the last one's
                }

                return _changes + (now?.Version ?? 0);
            }
        }

        public void Fill(NativeArray<byte> cells, Vector3 origin, Vector3Int size, float cell)
        {
            var solids = Billow.SmokeVolume.Solids;
            if (solids != null) solids.Fill(cells, origin, size, cell);
            else
                for (var i = 0; i < cells.Length; i++) cells[i] = 0;
        }
    }
}
