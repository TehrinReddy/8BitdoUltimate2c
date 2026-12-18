using System;
using System.Collections.Generic;
using Ultimate2CStudio.Models;

namespace Ultimate2CStudio.Services;

public class CircularityTracker
{
    public const int Sectors = 36;
    private readonly double[] _maxRadius = new double[Sectors];
    public double[] MaxRadii => _maxRadius;
    public int SamplesCollected { get; private set; }
    public double AverageErrorPercent { get; private set; }

    public void Reset()
    {
        Array.Clear(_maxRadius, 0, _maxRadius.Length);
        SamplesCollected = 0;
        AverageErrorPercent = 0;
    }

    public void Record(double x, double y)
    {
        double r = Math.Sqrt(x * x + y * y);
        if (r < 0.72) return; // only record outer rim sweep
        double angle = Math.Atan2(y, x);
        if (angle < 0) angle += Math.PI * 2;
        int sector = (int)(angle / (Math.PI * 2) * Sectors) % Sectors;
        if (r > _maxRadius[sector])
        {
            _maxRadius[sector] = Math.Min(r, 1.35);
            SamplesCollected++;
            RecomputeError();
        }
    }

    private void RecomputeError()
    {
        double errSum = 0;
        int count = 0;
        for (int i = 0; i < Sectors; i++)
        {
            if (_maxRadius[i] > 0.5)
            {
                errSum += Math.Abs(_maxRadius[i] - 1.0) * 100.0;
                count++;
            }
        }
        AverageErrorPercent = count > 0 ? errSum / count : 0;
    }
}

public class DriftAnalyzer
{
    public bool IsSampling { get; private set; }
    private double _sumX, _sumY, _maxMag;
    private int _count;

    public double AvgX { get; private set; }
    public double AvgY { get; private set; }
    public double MaxJitter { get; private set; }
    public int SampleCount => _count;

    public void Start()
    {
        _sumX = _sumY = _maxMag = 0;
        _count = 0;
        AvgX = AvgY = MaxJitter = 0;
        IsSampling = true;
    }

    public void Stop() => IsSampling = false;

    public void Record(double x, double y)
    {
        if (!IsSampling) return;
        _sumX += x;
        _sumY += y;
        double mag = Math.Sqrt(x * x + y * y);
        if (mag > _maxMag) _maxMag = mag;
        _count++;
        AvgX = _sumX / _count;
        AvgY = _sumY / _count;
        MaxJitter = _maxMag;
    }
}

public static class CurveMath
{
    public static (double x, double y) ApplyStickConfig(double rawX, double rawY, StickConfig cfg)
    {
        if (cfg.InvertX) rawX = -rawX;
        if (cfg.InvertY) rawY = -rawY;

        double exp = cfg.Curve switch
        {
            CurvePreset.Linear => 1.0,
            CurvePreset.Aggressive => 0.65,
            CurvePreset.Precision => 2.1,
            CurvePreset.Smooth => 1.6,
            _ => Math.Clamp(cfg.CurveExponent, 0.3, 4.0)
        };

        double inner = Math.Clamp(cfg.InnerDeadzone, 0, 0.6);
        double outer = Math.Clamp(cfg.OuterDeadzone, inner + 0.1, 1.0);
        double anti = Math.Clamp(cfg.AntiDeadzone, 0, 0.4);

        if (cfg.DeadzoneType == DeadzoneMode.Radial)
        {
            double mag = Math.Sqrt(rawX * rawX + rawY * rawY);
            if (mag <= inner) return (0, 0);
            double norm = Math.Clamp((mag - inner) / (outer - inner), 0, 1);
            double curved = Math.Pow(norm, exp);
            if (anti > 0) curved = anti + curved * (1 - anti);
            return (rawX / mag * curved, rawY / mag * curved);
        }
        else
        {
            return (ShapeAxis(rawX, inner, outer, anti, exp), ShapeAxis(rawY, inner, outer, anti, exp));
        }
    }

    public static double ShapeAxis(double v, double inner, double outer, double anti, double exp)
    {
        double sign = Math.Sign(v);
        double mag = Math.Abs(v);
        if (mag <= inner) return 0;
        double norm = Math.Clamp((mag - inner) / (outer - inner), 0, 1);
        double curved = Math.Pow(norm, exp);
        if (anti > 0) curved = anti + curved * (1 - anti);
        return sign * curved;
    }

    public static double ApplyTriggerCurve(double raw01, TriggerConfig cfg)
    {
        double inner = Math.Clamp(cfg.InnerDeadzone, 0, 0.5);
        double outer = Math.Clamp(cfg.OuterDeadzone, inner + 0.1, 1.0);
        if (raw01 <= inner) return 0;
        double norm = Math.Clamp((raw01 - inner) / (outer - inner), 0, 1);
        return Math.Pow(norm, Math.Clamp(cfg.CurveExponent, 0.3, 4.0));
    }
}
