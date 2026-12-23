using System;
using UnityEngine;

namespace Pyre
{
    /// <summary>What fire may cost: the grids, the passes, how many fires at once. Set <see cref="Fire.Budget"/> before the first fire (or at a change of quality).</summary>
    [Serializable]
    public struct FireBudget : IEquatable<FireBudget>
    {
        [Tooltip("Cells of the flow along a side of a fire's box (a multiple of 4). What burns is twice as fine.")] public int Cells;
        [Tooltip("Pressure passes in a step.")] public int Pressure;
        [Tooltip("Boxes of air that can burn at once; blasts beyond them join the nearest.")] public int Boxes;
        [Tooltip("Steps of a ray across a box.")] public int Steps;
        [Tooltip("Fragments in the air at once, in one box.")] public int Fragments;
        [Tooltip("Lamps shared by all the fires.")] public int Lights;

        public static FireBudget High => new FireBudget { Cells = 72, Pressure = 14, Boxes = 3, Steps = 150, Fragments = 160, Lights = 6 };
        public static FireBudget Medium => new FireBudget { Cells = 56, Pressure = 12, Boxes = 2, Steps = 110, Fragments = 110, Lights = 4 };
        public static FireBudget Low => new FireBudget { Cells = 40, Pressure = 10, Boxes = 2, Steps = 80, Fragments = 64, Lights = 3 };

        /// <summary>The same, made fit to use: whole groups of cells, nothing at zero.</summary>
        public FireBudget Sane() => new FireBudget
        {
            Cells = Mathf.Clamp(Cells / 4 * 4, 16, 128), Pressure = Mathf.Clamp(Pressure, 2, 60), Boxes = Mathf.Clamp(Boxes, 1, 6), Steps = Mathf.Clamp(Steps, 24, 300),
            Fragments = Mathf.Clamp(Fragments, 1, 512), Lights = Mathf.Clamp(Lights, 0, 16),
        };

        /// <summary>Video memory its grids take, bytes (with the boxes all in use).</summary>
        public long Bytes
        {
            get
            {
                long flow = (long)Cells * Cells * Cells, fine = flow * 8;
                var box = flow * (8 + 8 + 4 + 1) + fine * 8 * 8 / 7; // velocity, light, pressure, solids; what burns with its mips
                var shared = flow * (8 + 8 + 4 + 2) + fine * (8 * 8 / 7 + 8 + 4);
                return box * Boxes + shared;
            }
        }

        public bool Equals(FireBudget o) => Cells == o.Cells && Pressure == o.Pressure && Boxes == o.Boxes && Steps == o.Steps && Fragments == o.Fragments && Lights == o.Lights;
        public override bool Equals(object o) => o is FireBudget b && Equals(b);
        public override int GetHashCode() => HashCode.Combine(Cells, Pressure, Boxes, Steps, Fragments, Lights);
    }
}
