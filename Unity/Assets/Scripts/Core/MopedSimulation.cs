using System;

namespace Vzihk.Prediction
{
    public struct RiderInput
    {
        public uint Sequence;
        public sbyte Throttle, Steering;
        public bool Nitro;
    }

    public struct MopedState
    {
        public float X, Z, Yaw, Speed, Energy;
        public ushort BoostTicks, CooldownTicks;
        public byte Checkpoint;
        public ulong Laps;
        public uint AcceptedNitro, RejectedNitro;
    }

    // Shared deterministic, kinematic movement. The server receives INPUT, never a client position.
    public static class MopedSimulation
    {
        public const float TickSeconds = 1f / 30;
        public const float MaxSpeed = 13, BoostSpeed = 22;
        public const int Cooldown = 300, BoostDuration = 90, RechargeDelay = 15;
        public const float NitroCost = 100;
        public const float OuterX = 24, OuterZ = 36, InnerX = 11, InnerZ = 23, Radius = .65f;

        public static MopedState Spawn(int rider)
        {
            return new MopedState { X = -7 + rider * 3, Z = -29, Yaw = (float)Math.PI / 2, Energy = 100 };
        }

        public static MopedState Step(MopedState state, RiderInput input)
        {
            if (state.CooldownTicks > 0) state.CooldownTicks--;
            if (state.BoostTicks > 0)
            {
                state.BoostTicks--;
                state.Energy = state.BoostTicks == 0 ? 0 : Math.Max(0, state.Energy - 100f / BoostDuration);
            }
            else if (state.CooldownTicks <= Cooldown - RechargeDelay)
            {
                // Continuous full-tank recharge, with a brief empty hold so 0% is visible.
                state.Energy = state.CooldownTicks == 0 ? 100 : Math.Min(100, state.Energy + 100f / (Cooldown - RechargeDelay));
            }
            if (input.Nitro)
            {
                // Cooldown, fuel, and forward intent are checked again on the authoritative server.
                if (state.CooldownTicks == 0 && state.Energy >= 99.99f && input.Throttle > 0)
                {
                    state.Energy = 100;
                    state.CooldownTicks = Cooldown + BoostDuration;
                    state.BoostTicks = BoostDuration;
                    state.AcceptedNitro = input.Sequence;
                }
                else state.RejectedNitro = input.Sequence;
            }
            var boosting = state.BoostTicks > 0;
            var cap = boosting ? BoostSpeed : MaxSpeed;
            var targetSpeed = input.Throttle > 0 ? cap : 0;
            var acceleration = input.Throttle > 0 ? (boosting ? 28 : 9) : input.Throttle < 0 ? 22 : 3.5f;
            if (state.Speed > cap && input.Throttle > 0) acceleration = 12;
            var speedDelta = acceleration * TickSeconds;
            state.Speed = state.Speed < targetSpeed ? Math.Min(targetSpeed, state.Speed + speedDelta) : Math.Max(targetSpeed, state.Speed - speedDelta);
            // A moped turns while rolling. It cannot strafe or rotate on the spot.
            state.Yaw += input.Steering * 1.65f * Math.Min(1, state.Speed / 4) * TickSeconds;
            state.Yaw = (float)Math.IEEERemainder(state.Yaw, 2 * Math.PI);
            var dx = (float)Math.Sin(state.Yaw) * state.Speed * TickSeconds;
            var dz = (float)Math.Cos(state.Yaw) * state.Speed * TickSeconds;
            var x = Clamp(state.X + dx, -OuterX + Radius, OuterX - Radius);
            var z = Clamp(state.Z + dz, -OuterZ + Radius, OuterZ - Radius);
            // Swept axis-separated collision against the expanded inner island. No physics replay side effects.
            if (state.Z > -InnerZ - Radius && state.Z < InnerZ + Radius)
            {
                if (state.X <= -InnerX - Radius && x > -InnerX - Radius) x = -InnerX - Radius;
                if (state.X >= InnerX + Radius && x < InnerX + Radius) x = InnerX + Radius;
            }
            if (x > -InnerX - Radius && x < InnerX + Radius)
            {
                if (state.Z <= -InnerZ - Radius && z > -InnerZ - Radius) z = -InnerZ - Radius;
                if (state.Z >= InnerZ + Radius && z < InnerZ + Radius) z = InnerZ + Radius;
            }
            if (Math.Abs(x - state.X - dx) > .001f || Math.Abs(z - state.Z - dz) > .001f)
                state.Speed *= .82f;
            state.X = x; state.Z = z;
            CheckpointPosition(state.Checkpoint, out var cx, out var cz);
            if ((x - cx) * (x - cx) + (z - cz) * (z - cz) < 9 * 9)
            {
                state.Checkpoint++;
                if (state.Checkpoint == 4) { state.Checkpoint = 0; if (state.Laps < ulong.MaxValue) state.Laps++; }
            }
            return state;
        }

        public static void CheckpointPosition(int index, out float x, out float z)
        {
            x = index == 0 ? 17.5f : index == 2 ? -17.5f : 0;
            z = index == 1 ? 29.5f : index == 3 ? -29.5f : 0;
        }
        public static float Distance(MopedState a, MopedState b)
        {
            var x = a.X - b.X; var z = a.Z - b.Z; return (float)Math.Sqrt(x * x + z * z);
        }
        public static float Clamp(float value, float min, float max) { return Math.Max(min, Math.Min(max, value)); }
    }
}
