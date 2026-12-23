using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;

namespace Pyre
{
    /// <summary>A small random generator: the same seed gives the same explosion on every machine.</summary>
    public struct FireRandom
    {
        private uint _s;
        public FireRandom(uint seed) => _s = seed == 0 ? 0x9E3779B9u : seed;

        /// <summary>0 (included) .. 1 (not).</summary>
        public float Next()
        {
            _s ^= _s << 13;
            _s ^= _s >> 17;
            _s ^= _s << 5;
            return (_s >> 8) / 16777216f;
        }

        public uint NextSeed()
        {
            Next();
            return _s;
        }
    }

    /// <summary>
    /// The pieces an explosion throws: some skim the ground, most fly up in a fan, all slowed by the air. Each step gives
    /// the stretch every piece has flown, for the gas to be filled with earth along it.
    /// </summary>
    public sealed class Fragments
    {
        /// <summary>A stretch of one trail (as the GPU reads it).</summary>
        [StructLayout(LayoutKind.Sequential)]
        public struct Trail
        {
            public Vector3 From;
            public float Radius;
            public Vector3 To;
            public float Dust, Heat;
            private Vector3 _pad;
            public const int Stride = 48;
        }

        private struct Piece
        {
            public Vector3 At, Velocity;
            public float Radius, Age, Life;
        }

        public const float Drag = 3.2f, Gravity = 9.8f, GlowSeconds = 0.22f, Density = 4.5f;

        private readonly List<Piece> _pieces = new List<Piece>();
        public readonly Trail[] Trails;
        public int Count => _pieces.Count;

        public Fragments(int most) => Trails = new Trail[Mathf.Max(1, most)];

        public void Clear() => _pieces.Clear();

        public void Throw(Vector3 at, float radius, int count, Vector3 axis, float jet, ref FireRandom random)
        {
            for (var i = 0; i < count && _pieces.Count < Trails.Length; i++)
            {
                var low = i % 3 == 0;
                var up = (low ? 3f + 13f * random.Next() : 28f + 60f * Mathf.Pow(random.Next(), 0.8f)) * Mathf.Deg2Rad;
                var round = i * 2.39996f + 0.5f * random.Next(); // (the golden angle: a fan without gaps)
                var way = new Vector3(Mathf.Cos(up) * Mathf.Cos(round), Mathf.Sin(up), Mathf.Cos(up) * Mathf.Sin(round));
                if (jet > 0f && !low) way = Vector3.Slerp(way, axis, 0.7f * jet).normalized;
                var speed = radius * (low ? 5f + 7f * random.Next() : 7f + 11f * random.Next());
                var thick = random.Next();
                _pieces.Add(new Piece
                {
                    At = at + way * (radius * 0.55f), Velocity = way * speed, Life = 0.45f + 0.7f * random.Next(),
                    Radius = radius * (low ? 0.045f + 0.05f * thick : 0.03f + 0.055f * thick * thick),
                });
            }
        }

        /// <summary>Moves every piece on; the first <see cref="Count"/> (as it was before) of <see cref="Trails"/> are what they flew. Returns that number.</summary>
        public int Step(float dt)
        {
            var n = _pieces.Count;
            for (var i = 0; i < n; i++)
            {
                var p = _pieces[i];
                var from = p.At;
                p.Velocity = (p.Velocity + Vector3.down * (Gravity * dt)) * Mathf.Exp(-Drag * dt);
                p.At += p.Velocity * dt;
                p.Age += dt;
                Trails[i] = new Trail
                {
                    From = from, To = p.At, Radius = p.Radius * (0.25f + 0.9f * Mathf.Exp(-p.Age * 5f)),
                    Dust = Density * Mathf.Max(0f, 1f - p.Age / p.Life), Heat = 0.75f * Mathf.Clamp01(1f - p.Age / GlowSeconds),
                };
                _pieces[i] = p;
            }

            for (var i = n - 1; i >= 0; i--)
                if (_pieces[i].Age >= _pieces[i].Life) _pieces.RemoveAt(i);
            return n;
        }
    }
}
