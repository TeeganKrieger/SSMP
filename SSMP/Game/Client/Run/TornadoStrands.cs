// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;

namespace SSMP.Game.Client.Run;

/// <summary>
/// The shape of the whirl of silk threads, as plain numbers: strands on spirals around a standing body, all turning the
/// same way and climbing, each a ribbon with a solid core, a thin rim and a short soft edge. The near half of a spiral
/// and the far half are given apart, so that the body can be drawn between them. Nothing of the game is used here, so
/// that the shape can also be drawn outside of it. Units are those of the world, the middle of the body is at zero.
/// </summary>
internal sealed class TornadoStrands {
    public const int Most = 48, Samples = 30, Across = 6;
    public const int PerStrand = Samples * Across;
    public const int Points = Most * PerStrand;
    public const int Indices = (Samples - 1) * (Across - 1) * 6;

    private const int Seeds = 6;

    /// <summary>What the whirl is like at one moment.</summary>
    public struct State {
        /// <summary>How far it has turned and climbed; grown by the time passed, faster when fuller.</summary>
        public float Turned, Climbed, Time;

        /// <summary>How far the top lags behind.</summary>
        public float LeanX, LeanY;

        public float Fill, Amount, Strength, Rim, Thick;
        public float Red, Green, Blue;
        public float FullRed, FullGreen, FullBlue;

        /// <summary>How much of the threads has turned to the full color, one after the other.</summary>
        public float Turn;

        /// <summary>A short flash, 1 to 0, as it becomes full.</summary>
        public float Flash;

        /// <summary>
        /// The pose of the body: how far the head is ahead of the feet, how tall it is against standing, and how far
        /// the feet are above where they stand.
        /// </summary>
        public float Bend, Tall, Feet;

        /// <summary>
        /// The sides of the body's picture: no thread goes further beyond them than a little. Both zero for no limit.
        /// </summary>
        public float Left, Right;

        /// <summary>
        /// How much the body lies flat; then its middle, half its length (negative with the head to the left) and how
        /// far it is around it.
        /// </summary>
        public float Lie, LieX, LieY, LieHalf, LieRound;

        public bool Full;
    }

    private readonly bool _tight;
    private readonly float[] _seeds = new float[Most * Seeds];
    private readonly float[] _midX = new float[Samples], _midY = new float[Samples], _depth = new float[Samples];

    /// <summary>The points of all strands, one after the other.</summary>
    public readonly float[] X = new float[Points], Y = new float[Points];

    /// <summary>Four bytes of colour for each point, in the near mesh and in the far one.</summary>
    public readonly byte[] Near = new byte[Points * 4], Far = new byte[Points * 4];

    public TornadoStrands(bool tight) {
        _tight = tight;
        var random = new Random(tight ? 23 : 7);
        for (var i = 0; i < Most; i++) {
            for (var k = 0; k < Seeds; k++) _seeds[i * Seeds + k] = (float) random.NextDouble();
            // Spread evenly in height and around, by the golden ratio, so that no gap opens
            _seeds[i * Seeds] = Part(i * 0.618034f);
            _seeds[i * Seeds + 4] = Part(i * 0.381966f * 2.7f + 0.2f);
        }
    }

    /// <summary>How many turns a second.</summary>
    public static float TurnRate(float fill) => 0.8f + 1.6f * Clamp(fill);

    /// <summary>The triangles of all strands, to be cut off after those that are shown.</summary>
    public static int[] Triangles() {
        var made = new int[Most * Indices];
        var at = 0;
        for (var strand = 0; strand < Most; strand++) {
            for (var i = 0; i < Samples - 1; i++) {
                for (var j = 0; j < Across - 1; j++) {
                    var a = strand * PerStrand + i * Across + j;
                    made[at++] = a;
                    made[at++] = a + Across;
                    made[at++] = a + 1;
                    made[at++] = a + 1;
                    made[at++] = a + Across;
                    made[at++] = a + Across + 1;
                }
            }
        }

        return made;
    }

    private static float Part(float value) => value - (float) System.Math.Floor(value);

    private static float Clamp(float value) => value < 0f ? 0f : value > 1f ? 1f : value;

    private static float Smooth(float value) {
        value = Clamp(value);
        return value * value * (3f - 2f * value);
    }

    /// <summary>How far a thread may go beyond the body's sides, about a quarter of its width.</summary>
    private const float Beyond = 0.25f;

    /// <summary>Softly held: what goes further out is drawn in, never more than <see cref="Beyond"/>.</summary>
    private static float Held(float x, float left, float right) {
        var out_ = x > right ? x - right : x < left ? x - left : 0f;
        return out_ == 0f ? x : x - out_ + Beyond * (float) System.Math.Tanh(out_ / Beyond);
    }

    /// <summary>Make the strands of this moment. Returns how many there are.</summary>
    public int Build(in State state) {
        var fill = Clamp(state.Fill);
        // A few threads at first, then more and more; the last of them shows by the part that is left over
        var usual = (3.5f + (_tight ? 26.5f : 22.5f) * fill) * state.Amount;
        usual = usual < 2f ? 2f : usual > Most ? Most : usual;
        var count = (int) System.Math.Ceiling(usual);
        for (var i = 0; i < count; i++) Strand(i, fill, Clamp((usual - i) / 1.2f), state);
        return count;
    }

    private void Strand(int index, float fill, float there, in State state) {
        var seed = index * Seeds;
        float start = _seeds[seed], pace = _seeds[seed + 1], length = _seeds[seed + 2], wide = _seeds[seed + 3],
            around = _seeds[seed + 4], other = _seeds[seed + 5];

        // A few short ends that fly outwards
        var loose = index % (_tight ? 8 : 4) == (_tight ? 7 : 3);
        var turns = loose ? 0.22f + 0.18f * length : _tight ? 0.5f + 0.7f * length : 0.45f + 0.65f * length;
        var low = Part(start + state.Climbed * (0.17f + 0.1f * pace));
        var climb = loose ? 0.08f : turns * (_tight ? 0.17f : 0.24f);
        // Fades in at the feet and out at the top, where it starts again
        var alive = Smooth(low / 0.07f) * Smooth((1f - low) / 0.11f) * Smooth(there) * Clamp(state.Strength);
        var reach = (_tight ? 0.84f + 0.34f * wide : 0.68f + 0.62f * wide) * (1.15f - 0.27f * fill);
        // Wider when the body is low
        var broad = 1f + 0.5f * System.Math.Max(0f, 1f - state.Tall);
        // Every path is tipped its own way, so that strands cross as wound silk does and do not stack into rings
        var tip = (other - 0.5f) * (_tight ? 1f : 0.55f);
        var aside = (length - 0.5f) * (_tight ? 0.08f : 0.2f);
        var angle = (around + state.Turned * (0.9f + 0.2f * other)) * 2f * (float) System.Math.PI;

        for (var i = 0; i < Samples; i++) {
            var s = i / (Samples - 1f);
            var up = low * (1f - climb * 0.6f) + climb * s;
            var radius = _tight
                ? 0.26f + 0.46f * (float) System.Math.Sin(System.Math.PI * (0.06f + 0.84f * Clamp(up)))
                : 0.26f + 0.42f * up + 0.42f * up * up * up;
            radius *= reach;
            var height = -1.2f + up * (_tight ? 2.65f : 3f);
            if (loose) {
                radius *= 1f + 0.85f * s * s;
                height += 0.22f * s * s;
            }

            var turn = angle - (1f - s) * turns * 2f * (float) System.Math.PI;
            float sin = (float) System.Math.Sin(turn), cos = (float) System.Math.Cos(turn);
            var sway = 0.07f * (float) System.Math.Sin(state.Time * 1.9f + up * 2.2f);
            // The axis curves from the feet to the head: the hips stay over the feet, the head goes ahead
            var along = Clamp(up);
            var root = (float) System.Math.Sqrt(along);
            _midX[i] = radius * broad * cos + aside + state.Bend * along * root + (sway + state.LeanX) * along;
            if (state.Right > state.Left) _midX[i] = Held(_midX[i], state.Left, state.Right);
            // The paths stand across the axis
            var slope = 1.5f * state.Bend * root / (2.7f * System.Math.Max(0.4f, state.Tall));
            slope = slope < -0.6f ? -0.6f : slope > 0.6f ? 0.6f : slope;
            // A round path seen a little from above, each strand tipped a little differently
            var standing = height + radius * (0.3f * sin + tip * cos);
            _midY[i] = -1.2f + state.Feet + (standing + 1.2f) * state.Tall - radius * cos * slope + state.LeanY * along;
            if (state.Lie > 0f) {
                // Around a body that lies: rings slanted by 45 degrees, which wander from the feet to the head
                var round = state.LieRound * reach * (loose ? 1f + 0.85f * s * s : 1f);
                var flatX = state.LieX + (Clamp(up) - 0.5f) * 2f * state.LieHalf + round * (cos + 0.3f * sin);
                var flatY = state.LieY + round * (cos - 0.15f * sin);
                _midX[i] += (flatX - _midX[i]) * state.Lie;
                _midY[i] += (flatY - _midY[i]) * state.Lie;
            }

            _depth[i] = sin;
        }

        var core = (_tight ? 0.0125f : 0.018f) * state.Thick * (0.8f + 0.4f * fill) * (0.75f + 0.5f * other) *
                   (loose ? 0.7f : 1f);
        // Each thread turns to the full color at its own time, so that the whole is never a muddy middle
        var turned = Clamp((state.Turn * 1.08f - Part(index * 0.754878f + 0.13f)) / 0.08f);
        float ownRed = state.Red + (state.FullRed - state.Red) * turned,
            ownGreen = state.Green + (state.FullGreen - state.Green) * turned,
            ownBlue = state.Blue + (state.FullBlue - state.Blue) * turned;
        var dark = System.Math.Max(ownRed, System.Math.Max(ownGreen, ownBlue)) < 0.45f;
        // A pale rim around dark silk, a dark one around light silk: seen on any ground
        float rimRed = dark ? 0.8f : ownRed * 0.3f,
            rimGreen = dark ? 0.79f : ownGreen * 0.28f,
            rimBlue = dark ? 0.92f : ownBlue * 0.3f,
            rimAlpha = Clamp((dark ? 0.9f : 0.55f) * state.Rim);
        var rim = state.Rim <= 0f ? 0f : dark ? 0.015f : 0.012f;

        for (var i = 0; i < Samples; i++) {
            var s = i / (Samples - 1f);
            int before = i == 0 ? 0 : i - 1, after = i == Samples - 1 ? i : i + 1;
            float alongX = _midX[after] - _midX[before], alongY = _midY[after] - _midY[before];
            var size = (float) System.Math.Sqrt(alongX * alongX + alongY * alongY);
            float sideX = size > 0f ? -alongY / size : 0f, sideY = size > 0f ? alongX / size : 1f;

            // Thin at both ends and fullest towards the leading one, which shows which way it goes; a loose end thins
            // towards where it flies
            var taper = (float) System.Math.Sqrt(System.Math.Max(
                0f, (float) System.Math.Sin(System.Math.PI * (loose ? 0.3f + 0.7f * s : (float) System.Math.Pow(s, 1.6)))
            ));
            var near = Smooth(0.5f - _depth[i] * 3f);
            var thin = 0.35f + 0.65f * taper;
            var shade = alive * Clamp(taper * 2.5f);
            // A little light towards the leading end when full
            var light = System.Math.Max(state.Full ? 0.4f * s * s * s : 0f, state.Flash);

            var point = index * PerStrand + i * Across;
            var coreAlpha = shade;
            var upperAlpha = shade * (rim > 0f ? rimAlpha : 0.5f);
            var lowerAlpha = shade * (rim > 0f ? rimAlpha * 0.25f : 0.5f);
            var coreRed = ownRed + (1f - ownRed) * light;
            var coreGreen = ownGreen + (1f - ownGreen) * light;
            var coreBlue = ownBlue + (1f - ownBlue) * light;
            for (var j = 0; j < Across; j++) {
                var out_ = j < 3 ? -1f : 1f;
                var row = j < 3 ? 2 - j : j - 3;
                var away = (core + (row > 0 ? rim : 0f) + (row > 1 ? 0.012f : 0f)) * thin * out_;
                X[point + j] = _midX[i] + sideX * away;
                Y[point + j] = _midY[i] + sideY * away;

                // The rim is the light that catches the upper side; the lower one has only a trace of it
                var alpha = row == 0 ? coreAlpha : row == 1 ? (sideY * out_ > 0f ? upperAlpha : lowerAlpha) : 0f;
                var red = row == 0 ? coreRed : rimRed;
                var green = row == 0 ? coreGreen : rimGreen;
                var blue = row == 0 ? coreBlue : rimBlue;
                var at = (point + j) * 4;
                Near[at] = (byte) (red * 255f);
                Near[at + 1] = (byte) (green * 255f);
                Near[at + 2] = (byte) (blue * 255f);
                Near[at + 3] = (byte) (alpha * near * 255f);
                // Behind: darker and fainter
                Far[at] = (byte) (red * 158f);
                Far[at + 1] = (byte) (green * 158f);
                Far[at + 2] = (byte) (blue * 168f);
                Far[at + 3] = (byte) (alpha * (1f - near) * 191f);
            }
        }
    }
}
