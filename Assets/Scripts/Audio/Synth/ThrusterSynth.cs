using System;

namespace CarRace.UnityGame.Audio
{
    /// <summary>
    /// The flying car's own sounds (PLAN_IMAGINARY_CIRCUIT.md), from what its fan and thrusters
    /// are doing:
    ///
    ///   Boost: the rear jets, cold air leaving at about 590 m/s, a broad roar weighted low.
    ///   Lift and attitude: the smaller corner jets, a brighter hiss.
    ///   Fan: a whine at its blade rate over a hum a quarter as high. Sealed, the fan works
    ///   against the skirts and runs lower; with the seal gone it breathes free and climbs.
    ///
    /// Set the fields from the game; call Next once per output sample.
    /// </summary>
    public sealed class ThrusterSynth
    {
        /// <summary>0 to 1: the rear thrusters' share of their full thrust.</summary>
        public float Boost;
        /// <summary>0 to 1: the lift thrusters', and the attitude thrusters' share of their torque.</summary>
        public float Lift, Attitude;
        /// <summary>0 to 1: the fan's setting, and the share of the skirts sealing.</summary>
        public float Fan, Seal;
        public float Volume = 1f;

        const float BladeHz = 1150f;

        readonly float _sampleRate;
        Noise _noise;
        Smoothed _boost, _lift, _attitude, _fan, _seal;
        Biquad _roar, _roarLow, _hiss, _breath;
        float _blade, _hum;

        public ThrusterSynth(float sampleRate, uint seed = 11)
        {
            _sampleRate = sampleRate;
            _noise = new Noise(seed);
            _boost = new Smoothed(0f, 0.04f, sampleRate);
            _lift = new Smoothed(0f, 0.04f, sampleRate);
            _attitude = new Smoothed(0f, 0.03f, sampleRate);
            _fan = new Smoothed(0f, 0.6f, sampleRate);          // a fan spins up and down, it does not switch
            _seal = new Smoothed(1f, 0.25f, sampleRate);
            _roar = Biquad.Make(Biquad.Kind.BandPass, 1200f, 0.6f, sampleRate);
            _roarLow = Biquad.Make(Biquad.Kind.LowPass, 250f, 0.7f, sampleRate);
            _hiss = Biquad.Make(Biquad.Kind.BandPass, 3200f, 0.9f, sampleRate);
            _breath = Biquad.Make(Biquad.Kind.BandPass, BladeHz, 12f, sampleRate);
        }

        public float Next()
        {
            float boost = _boost.Toward(Math.Clamp(Boost, 0f, 1f));
            float lift = _lift.Toward(Math.Clamp(Lift, 0f, 1f));
            float attitude = _attitude.Toward(Math.Clamp(Attitude, 0f, 1f));
            float fan = _fan.Toward(Math.Clamp(Fan, 0f, 1f));
            float seal = _seal.Toward(Math.Clamp(Seal, 0f, 1f));
            float white = _noise.Next();

            float jets = (_roar.Process(white) * 0.45f + _roarLow.Process(white) * 0.6f) * boost
                       + _hiss.Process(white) * 0.4f * MathF.Min(1f, lift + 0.5f * attitude);

            // The blade rate, up a sixth unsealed, and the hum; both scale with how fast it spins.
            float hz = BladeHz * fan * (1f + 0.17f * (1f - seal));
            _blade += hz / _sampleRate;
            if (_blade >= 1f) _blade -= 1f;
            _hum += hz * 0.25f / _sampleRate;
            if (_hum >= 1f) _hum -= 1f;
            _breath.Tune(MathF.Max(hz, 40f));
            float whine = (MathF.Sin(2f * MathF.PI * _blade) * 0.05f + MathF.Sin(2f * MathF.PI * _hum) * 0.07f
                         + _breath.Process(white) * 0.6f) * fan;

            return MathF.Tanh((jets + whine) * 1.3f) * Volume;
        }
    }
}
