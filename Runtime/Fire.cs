using System;
using Unity.Collections;
using UnityEngine;

namespace Pyre
{
    /// <summary>What is solid, for the fire: the game fills the grid's cells from its own world.</summary>
    public interface IFireSolids
    {
        /// <summary>Changes whenever the ground has changed (the fire then asks again).</summary>
        int Version { get; }

        /// <summary>Fills <paramref name="cells"/> (x + y·size.x + z·size.x·size.y) for the box at <paramref name="origin"/>: 255 solid, less than 192 air.</summary>
        void Fill(NativeArray<byte> cells, Vector3 origin, Vector3Int size, float cell);
    }

    /// <summary>Where the fire's smoke goes. With Billow installed this is done for you (Pyre.Billow).</summary>
    public interface IFireSmoke
    {
        /// <summary>Called every frame a fire smokes. <paramref name="heat"/> 0 creeps, 1-2 rises.</summary>
        void Emit(Vector3 position, float radius, Vector3 velocity, float densityPerSecond, float heat, Color colour);
    }

    /// <summary>What is burning, read back from the GPU (for tests and tools: it waits for the GPU).</summary>
    public struct FireMeasure
    {
        /// <summary>Volume of what glows as flame, m³, its middle and its bounds.</summary>
        public float Flame;
        public Vector3 Centre, Min, Max;
        /// <summary>The hottest cell (1 = white).</summary>
        public float Hottest;
        /// <summary>Earth and soot in the air: density × m³, and its middle.</summary>
        public float Dust;
        public Vector3 DustCentre;
        /// <summary>Unburnt fuel left: amount × m³.</summary>
        public float Fuel;
        /// <summary>Cells holding something that is not a number (always 0, or the simulation is broken).</summary>
        public int Broken;
    }

    /// <summary>
    /// Explosions and fire. <see cref="Explode"/> once; <see cref="Burn"/> and <see cref="Jet"/> every frame they burn.
    /// Add <see cref="PyreFeature"/> to the renderer to see them.
    /// </summary>
    public static class Fire
    {
        public static IFireSolids Solids;
        public static IFireSmoke Smoke;
        /// <summary>The wind that leans the flames, m/s.</summary>
        public static Func<Vector3> WindSource;
        public static Vector3 Wind => WindSource?.Invoke() ?? Vector3.zero;

        private static FireBudget _budget = FireBudget.High;

        /// <summary>What fire may cost. A change puts out what burns.</summary>
        public static FireBudget Budget
        {
            get => _budget;
            set
            {
                value = value.Sane();
                if (value.Equals(_budget)) return;
                _budget = value;
                if (FireVolume.Instance != null) FireVolume.Instance.Rebuild();
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Forget()
        {
            Solids = null;
            Smoke = null;
            WindSource = null;
            _budget = FireBudget.High;
        }

        /// <summary>Makes the grids and builds the GPU programs now (call it while the game loads), so that the first blast costs no hitch.</summary>
        public static void Prepare() => FireVolume.Ensure();

        public static void Explode(Vector3 position, in Explosion explosion)
        {
            var volume = FireVolume.Ensure();
            if (volume != null) volume.Explode(position, explosion);
        }

        /// <summary>
        /// A patch of ground (oil, wood, glue) burns here this frame. <paramref name="smoke"/>: density per second handed on.
        /// </summary>
        public static void Burn(Vector3 position, float radius = 0.42f, float intensity = 1f, float smoke = 0f)
        {
            var volume = FireVolume.Ensure();
            if (volume != null) volume.Burn(position, radius, intensity, smoke);
        }

        /// <summary>
        /// A jet of burning fuel this frame, <paramref name="length"/> metres long. What it meets stops it by itself, if
        /// <see cref="Solids"/> knows it; <paramref name="stop"/> cuts it short of what they do not know (0 = nothing).
        /// </summary>
        public static void Jet(Vector3 from, Vector3 direction, float length, float stop = 0f)
        {
            var volume = FireVolume.Ensure();
            if (volume != null) volume.Jet(from, direction, stop > 0f ? Mathf.Min(stop, length) : length);
        }

        /// <summary>Is anything burning or settling?</summary>
        public static bool Burning => FireVolume.Instance != null && FireVolume.Instance.ActiveBoxes > 0;

        /// <summary>Lamps lit by fires now.</summary>
        public static int LightsOn => FireVolume.Instance != null ? FireVolume.Instance.LightsOn : 0;

        /// <summary>What is burning, all of it. Slow: for tests.</summary>
        public static FireMeasure Measure() => FireVolume.Instance != null ? FireVolume.Instance.Measure() : default;

        /// <summary>Puts everything out at once.</summary>
        public static void Clear()
        {
            if (FireVolume.Instance != null) FireVolume.Instance.Clear();
        }
    }
}
