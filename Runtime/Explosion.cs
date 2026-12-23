using UnityEngine;

namespace Pyre
{
    /// <summary>
    /// One explosion, in numbers. Start from <see cref="Of"/> and change what differs. Lengths in metres, colours linear.
    /// </summary>
    public struct Explosion
    {
        /// <summary>Radius of the ball of fire at its widest.</summary>
        public float Radius;
        /// <summary>The open side: where a directed charge throws its fire (<see cref="Jet"/>). Up for a plain blast.</summary>
        public Vector3 Axis;
        /// <summary>0 = a ball, 1 = all of it thrown along <see cref="Axis"/>.</summary>
        public float Jet;
        /// <summary>How much burns: 0.6 is a high explosive (short fire, much earth), 1 is petrol.</summary>
        public float Fuel;
        /// <summary>How hard the burning gas swells, 0..1.</summary>
        public float Force;
        /// <summary>Earth in the first burst, 0..1.</summary>
        public float Dust;
        /// <summary>Colour of the earth thrown up.</summary>
        public Color DustColour;
        /// <summary>Fragments thrown through the cloud, each with its own trail of earth.</summary>
        public int Fragments;
        /// <summary>Strength of its front (the shell of squeezed air that bends the view as it passes), 0..1.</summary>
        public float Front;
        /// <summary>Room to leave round it for blasts that follow close by (a string of crackers), across; 0 = its own size.</summary>
        public float Room;
        /// <summary>The same seed gives the same explosion; 0 = a new one each time.</summary>
        public uint Seed;

        /// <summary>The light it throws: strength at the flash (0 = no light), reach, and how long its glow lasts (s).</summary>
        public float LightIntensity, LightRange, LightSeconds;
        public Color LightColour;

        /// <summary>Smoke handed on (<see cref="Fire.Smoke"/>): density per second at the source (0 = none), for how long, how fast it climbs.</summary>
        public float SmokeRate, SmokeSeconds, SmokeRise;
        public Color SmokeColour;

        /// <summary>A plain blast with a fire ball of this radius, with light and smoke to match.</summary>
        public static Explosion Of(float radius) => new Explosion
        {
            Radius = radius, Axis = Vector3.up, Jet = 0f, Fuel = 0.6f, Force = 1f, Dust = 0.4f, DustColour = new Color(0.37f, 0.31f, 0.25f), Fragments = 90, Front = 1f,
            LightIntensity = 5f + 4f * radius, LightRange = 3f + 6f * radius, LightSeconds = 0.4f + 0.12f * radius,
            LightColour = new Color(1f, 0.72f, 0.38f),
            SmokeRate = 0.6f, SmokeSeconds = 0.5f + 0.1f * radius, SmokeRise = 1.5f + 0.3f * radius, SmokeColour = new Color(0.3f, 0.29f, 0.28f),
        };

        /// <summary>How wide the box of air it burns in must be.</summary>
        public float BoxSize => Mathf.Clamp(Mathf.Max(Radius * Mathf.Lerp(4.6f, 5.4f, Jet), Room), 2.6f, 18f);

        /// <summary>The middle of that box: most of it above the charge, or out along the axis.</summary>
        public Vector3 BoxCentre(Vector3 at) => at + Vector3.up * (0.336f * BoxSize * (1f - Jet)) + Axis * (0.41f * BoxSize * Jet);

        /// <summary>Strength of the light <paramref name="age"/> seconds after: a hard flash, then the glow of the ball dying with it.</summary>
        public float LightAt(float age)
        {
            if (age < 0f || LightSeconds <= 0f || age >= LightSeconds) return 0f;
            return LightIntensity * (Mathf.Exp(-age / 0.06f) + 0.4f * (1f - age / LightSeconds));
        }

        /// <summary>Is the fire of it still being fed smoke to hand on?</summary>
        public bool Smokes(float age) => SmokeRate > 0f && age >= 0f && age < SmokeSeconds;
    }
}
