using UnityEngine;
using UnityEngine.UI;

[RequireComponent(typeof(CanvasRenderer))]
public sealed class FleetTimeline : MaskableGraphic
{
    private ContactStrip strip;
    private int offset;
    private float burn,deadline,opportunity;
    private bool uploading;

    internal void Set(ContactStrip data, double time, double burnSeconds,double due=-1,bool active=false,double window=-1)
    {
        int start = data == null ? 0 : Mathf.Clamp((int)((time - data.Epoch) / ContactStrip.Step), 0, ContactStrip.Count);
        float marker = (float)(burnSeconds / ContactStrip.Horizon);
        float end=(float)(due/ContactStrip.Horizon);
        float pass=(float)(window/ContactStrip.Horizon);
        if (strip == data && start == offset && burn == marker && deadline==end && uploading==active && opportunity==pass) return;
        opportunity=pass;
        deadline=end;
        uploading=active;
        strip = data;
        offset = start;
        burn = marker;
        SetVerticesDirty();
    }

    protected override void OnPopulateMesh(VertexHelper vh)
    {
        vh.Clear();
        var r = rectTransform.rect;
        void Bar(float left, float right, float height, Color32 tint)
        {
            float x = r.xMin + r.width * left, end = r.xMin + r.width * right;
            int n = vh.currentVertCount;
            vh.AddVert(new Vector3(x,-height), tint, Vector2.zero);
            vh.AddVert(new Vector3(x,height), tint, Vector2.zero);
            vh.AddVert(new Vector3(end,height), tint, Vector2.zero);
            vh.AddVert(new Vector3(end,-height), tint, Vector2.zero);
            vh.AddTriangle(n,n+1,n+2);
            vh.AddTriangle(n,n+2,n+3);
        }
        Bar(0,1,8,new Color32(27,60,79,255));
        if (strip != null)
        {
            for (int i=offset; i<strip.Valid-1; i++)
            {
                if (!strip.Samples[i]) continue;
                int first=i;
                while (i+1<strip.Valid-1 && strip.Samples[i+1]) i++;
                Bar((first-offset)/(float)ContactStrip.Count,(i+1-offset)/(float)ContactStrip.Count,8,new Color32(65,222,189,255));
            }
        }
        for (int i=1;i<6;i++) Bar(i/6f,i/6f+.002f,11,new Color32(104,149,172,255));
        if (uploading) Bar(0,.009f,13,new Color32(85,163,255,255));
        else if (opportunity>=0 && opportunity<=1 && opportunity<deadline)
            Bar(opportunity,opportunity+.006f,12,new Color32(158,205,255,255));
        if (deadline>=0 && deadline<=1) Bar(deadline-.003f,deadline+.003f,14,new Color32(251,135,177,255));
        if (burn>=0 && burn<=1) Bar(burn-.003f,burn+.003f,14,new Color32(255,188,87,255));
    }
}
