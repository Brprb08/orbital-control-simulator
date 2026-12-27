using UnityEngine;

public class ManeuverNodeVisualController : MonoBehaviour
{
    private const float MarkerPickupRadius = 4.5f;

    public void SetupNodeVisuals(ManeuverNode node, bool isPreview, ManeuverNodeManager manager)
    {
        if (node == null)
            return;

        if (node.marker == null)
            node.marker = new GameObject();

        node.marker.name = isPreview ? "ManeuverNodePreview" : "ManeuverNode";
        node.marker.transform.position = node.position;

        var col = node.marker.GetComponent<SphereCollider>();
        if (col == null)
            col = node.marker.AddComponent<SphereCollider>();

        col.isTrigger = isPreview;
        col.radius = MarkerPickupRadius;
        col.enabled = true;

        if (isPreview)
        {
            var drag = node.marker.GetComponent<NodeDragHandle>();
            if (drag == null)
            {
                drag = node.marker.AddComponent<NodeDragHandle>();
                drag.Init(manager);
            }
        }
        else
        {
            var drag = node.marker.GetComponent<NodeDragHandle>();
            if (drag != null)
                Destroy(drag);

            col.enabled = false;
        }
    }

    public void DestroyVisual(ManeuverNode node)
    {
        if (node == null || node.marker == null) return;
        Destroy(node.marker);
        node.marker = null;
    }

}
