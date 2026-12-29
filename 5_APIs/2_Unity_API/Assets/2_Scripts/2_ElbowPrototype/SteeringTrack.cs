using UnityEngine;

/// <summary>All geometry is visual only. The measured ring centre is never projected onto the wire.</summary>
public class SteeringTrack : MonoBehaviour
{
    public SteeringProtocol.Axis Axis { get; private set; }
    public Vector3 StagingPoint => Axis.origin - Axis.direction * SteeringProtocol.StagingOffset;
    public float Length => SteeringProtocol.Length;

    private Renderer wire, start, goal;
    private Mesh ringMesh, guideMesh, gateMesh;
    private Renderer entrance, exit, centre;
    private bool pilot, acquisition;
    public bool WireVisible => wire.enabled;

    public Transform Init(Material marker, Material solid, out Renderer ring)
    {
        ringMesh = Torus(SteeringProtocol.RingInnerDiameter, SteeringProtocol.RingThickness);
        guideMesh = Torus(0.078f, 0.004f);
        ring = AddMesh("Moving ring", ringMesh, solid);
        gateMesh = Torus(SteeringProtocol.Width, .002f);
        entrance = AddMesh("Entrance aperture", gateMesh, solid);
        exit = AddMesh("Target aperture", gateMesh, solid);
        SetColor(exit, new Color(.20f, .6f, 1f));
        var dot = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        dot.name = "Cursor centre";
        dot.transform.SetParent(ring.transform, false);
        dot.transform.localScale = Vector3.one * .006f;
        dot.GetComponent<Collider>().enabled = false;
        centre = dot.GetComponent<Renderer>();
        SetMaterial(centre, solid);
        centre.enabled = false;
        start = AddMesh("Staging guide", guideMesh, marker);
        goal = AddMesh("Exit guide", guideMesh, marker);
        var rod = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        rod.name = "Wire";
        rod.transform.SetParent(transform, false);
        // A Unity cylinder is two units tall, along local Y.
        rod.transform.localScale = new Vector3(SteeringProtocol.WireDiameter, Length / 2, SteeringProtocol.WireDiameter);
        var collider = rod.GetComponent<Collider>();
        collider.enabled = false;
        if (Application.isPlaying) Destroy(collider);
        wire = rod.GetComponent<Renderer>();
        SetMaterial(wire, solid);
        SetColor(wire, new Color(0.46f, 0.77f, 0.88f));
        Show(false);
        return ring.transform;
    }

    private static void SetMaterial(Renderer r, Material material)
    {
        r.sharedMaterial = material;
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        r.receiveShadows = false;
    }

    private Renderer AddMesh(string label, Mesh mesh, Material material)
    {
        var obj = new GameObject(label);
        obj.transform.SetParent(transform, false);
        obj.AddComponent<MeshFilter>().sharedMesh = mesh;
        var r = obj.AddComponent<MeshRenderer>();
        SetMaterial(r, material);
        return r;
    }

    // Local XY hoop with its aperture along Z. The inner edge determines clearance.
    public static Mesh Torus(float innerDiameter, float thickness)
    {
        const int segments = 64, sides = 12;
        float radius = (innerDiameter + thickness) / 2, tube = thickness / 2;
        var vertices = new Vector3[segments * sides];
        var triangles = new int[vertices.Length * 6];
        int k = 0;
        for (int i = 0; i < segments; i++)
        {
            float angle = 2 * Mathf.PI * i / segments;
            var radial = new Vector3(Mathf.Cos(angle), Mathf.Sin(angle), 0);
            for (int j = 0; j < sides; j++)
            {
                float v = 2 * Mathf.PI * j / sides;
                int a = i * sides + j, b = ((i + 1) % segments) * sides + j;
                int step = (j + 1) % sides - j;
                vertices[a] = radial * (radius + tube * Mathf.Cos(v)) + Vector3.forward * (tube * Mathf.Sin(v));
                triangles[k++] = a; triangles[k++] = b; triangles[k++] = a + step;
                triangles[k++] = a + step; triangles[k++] = b; triangles[k++] = b + step;
            }
        }
        var mesh = new Mesh { name = "Ring", vertices = vertices, triangles = triangles };
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        return mesh;
    }

    public void Build(Vector3[] worldPoints, bool isPilot = false, bool isTA = false)
    {
        pilot = isPilot;
        acquisition = isTA;
        centre.enabled = pilot;
        Axis = new SteeringProtocol.Axis(worldPoints[0], worldPoints[1]);
        var rotation = Quaternion.LookRotation(Axis.direction, Vector3.up);
        wire.transform.SetPositionAndRotation((worldPoints[0] + worldPoints[1]) / 2,
            Quaternion.FromToRotation(Vector3.up, Axis.direction));
        start.transform.SetPositionAndRotation(StagingPoint, rotation);
        goal.transform.SetPositionAndRotation(worldPoints[1], rotation);
        entrance.transform.SetPositionAndRotation(worldPoints[0], rotation);
        exit.transform.SetPositionAndRotation(worldPoints[1], rotation);
        SetGuides(Color.white);
    }

    public void Show(bool visible)
    {
        start.enabled = goal.enabled = visible;
        wire.enabled = visible && !acquisition;
        entrance.enabled = exit.enabled = visible && pilot;
    }

    public void HideStart() => start.enabled = entrance.enabled = false;
    public void SetGuides(Color staging)
    {
        SetColor(start, staging);
        SetColor(entrance, staging);
        SetColor(goal, new Color(0.14f, 0.46f, 1f));
    }

    private static MaterialPropertyBlock block;
    public static void SetColor(Renderer r, Color c)
    {
        if (r == null) return;
        if (block == null) block = new MaterialPropertyBlock();
        r.GetPropertyBlock(block);
        block.SetColor("_BaseColor", c);
        block.SetColor("_Color", c);
        r.SetPropertyBlock(block);
    }

    private void OnDestroy()
    {
        if (Application.isPlaying) { Destroy(ringMesh); Destroy(guideMesh); Destroy(gateMesh); }
        else { DestroyImmediate(ringMesh); DestroyImmediate(guideMesh); DestroyImmediate(gateMesh); }
    }
}
