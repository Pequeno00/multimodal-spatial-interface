using UnityEngine;
public class OneEuroFilter
{
    private float minCutoff = 1.0f;
    private float beta = 0.0f;
    private float dCutoff = 1.0f;

    private bool initialized = false;
    private float prevRaw;        
    private float prevFiltered; 
    private float dxHat;          

    public OneEuroFilter(float minCutoff, float beta, float dCutoff)
    {
        this.minCutoff = minCutoff;
        this.beta = beta;
        this.dCutoff = dCutoff;
    }

    public float Filter(float value, float dt)
    {
        if (!initialized)
        {
            prevRaw = value;
            prevFiltered = value;
            dxHat = 0;
            initialized = true;
            return value;
        }

        if (dt <= 0)
        {
            return prevFiltered;
        }

        float rawSpeed = (value - prevRaw) / dt;
        float smoothSpeed = dxHat + Alpha(dt, dCutoff) * (rawSpeed - dxHat);
        float cutoff = minCutoff + beta * UnityEngine.Mathf.Abs(smoothSpeed);
        float filteredValue = prevFiltered + Alpha(dt, cutoff) * (value - prevFiltered);

        prevRaw = value;
        prevFiltered = filteredValue;
        dxHat = smoothSpeed;

        return filteredValue;
    }

    private float Alpha(float dt, float cutoff)
    {
        float alpha = 1- Mathf.Exp(-2 * UnityEngine.Mathf.PI * cutoff * dt);
        return alpha;
    }

    public void Reset()
    {
        initialized = false;
    }
}