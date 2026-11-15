using System;
using System.Collections.Generic;

namespace Vzihk.Prediction
{
    // Render remote riders on a delayed server timeline instead of chasing jittery packet arrivals.
    public sealed class VisualStateBuffer
    {
        private struct Sample { public double Time; public MopedState State; }
        private readonly List<Sample> samples = new List<Sample>();
        private double clockOffset, minimumOffset = double.PositiveInfinity, lastRenderTime = double.NegativeInfinity;
        private uint lastTick;
        private double offsetEpoch;
        public bool HasSamples => samples.Count > 0;
        public void Add(uint tick, MopedState state, double receivedAt)
        {
            if (samples.Count > 0 && tick <= lastTick) return;
            lastTick = tick;
            var time = tick * (double)MopedSimulation.TickSeconds;
            var offset = receivedAt - time;
            // Age the estimate so switching emulation profiles does not leave remote riders on an old clock.
            if (samples.Count == 0 || receivedAt - offsetEpoch >= 1)
            {
                offsetEpoch = receivedAt; minimumOffset = offset;
            }
            else minimumOffset = Math.Min(minimumOffset, offset);
            clockOffset = samples.Count == 0 ? offset : clockOffset + (minimumOffset - clockOffset) * .04;
            samples.Add(new Sample { Time = time, State = state });
            if (samples.Count > 48) samples.RemoveAt(0);
        }
        public MopedState Evaluate(double now)
        {
            if (samples.Count == 0) return default;
            var target = Math.Max(lastRenderTime, now - clockOffset - .10);
            lastRenderTime = target;
            while (samples.Count > 2 && samples[1].Time <= target) samples.RemoveAt(0);
            if (samples.Count == 1 || target <= samples[0].Time) return samples[0].State;
            var a = samples[0]; var b = samples[1];
            if (target >= b.Time)
            {
                // Cover one missing frame with bounded extrapolation; never change simulation state.
                var result = b.State;
                var dt = Math.Min(.05, target - b.Time);
                if (b.Time > a.Time)
                {
                    result.X += (b.State.X - a.State.X) / (float)(b.Time - a.Time) * (float)dt;
                    result.Z += (b.State.Z - a.State.Z) / (float)(b.Time - a.Time) * (float)dt;
                }
                return result;
            }
            return Interpolate(a.State, b.State, (float)((target - a.Time) / (b.Time - a.Time)));
        }
        public static MopedState Interpolate(MopedState a, MopedState b, float t)
        {
            t = Math.Max(0, Math.Min(1, t));
            var result = b;
            result.X = a.X + (b.X - a.X) * t; result.Z = a.Z + (b.Z - a.Z) * t;
            result.Yaw = a.Yaw + (float)Math.IEEERemainder(b.Yaw - a.Yaw, 2 * Math.PI) * t;
            result.Speed = a.Speed + (b.Speed - a.Speed) * t; result.Energy = a.Energy + (b.Energy - a.Energy) * t;
            return result;
        }
    }
}
