// Copyright Regram contributors. Distributed under the GNU GPL v3.0.
using System;

namespace Telegram.Tau.Core;

public static class TauVolumeHelper
{
    /// <summary>Convert a normalized slider position to the player's linear amplitude gain.</summary>
    public static double ToPerceptualGain(double linear)
    {
        double clamped = double.IsNaN(linear) ? 0 : Math.Clamp(linear, 0, 1);
        return Math.Pow(clamped, 3);
    }
}
