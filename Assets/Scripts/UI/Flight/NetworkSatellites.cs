using UnityEngine;
using UnityEngine.UI;

// One non-interactive mesh keeps the planning map clickable even with a large fleet.
[ExecuteAlways, RequireComponent(typeof(CanvasRenderer))]
public sealed class NetworkSatellites : MaskableGraphic
{
    internal Vector2[] Points;
    internal bool[] Connected;

    protected override void OnPopulateMesh(VertexHelper mesh)
    {
        mesh.Clear();
        if (Points==null) return;
        void Diamond(Vector2 p,float radius,Color32 shade)
        {
            int n=mesh.currentVertCount;
            mesh.AddVert(p+Vector2.up*radius,shade,Vector2.zero);
            mesh.AddVert(p+Vector2.right*radius,shade,Vector2.zero);
            mesh.AddVert(p+Vector2.down*radius,shade,Vector2.zero);
            mesh.AddVert(p+Vector2.left*radius,shade,Vector2.zero);
            mesh.AddTriangle(n,n+1,n+2);
            mesh.AddTriangle(n,n+2,n+3);
        }
        for(int i=0;i<Points.Length;i++)
        {
            Diamond(Points[i],5,new Color32(2,14,26,255));
            Diamond(Points[i],3.5f,Connected[i] ? new Color32(75,255,179,255) : new Color32(240,248,255,255));
        }
    }
}
