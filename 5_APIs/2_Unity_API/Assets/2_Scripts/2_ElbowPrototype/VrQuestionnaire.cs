using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR.Hands;

/// <summary>
/// The per-block questionnaire inside VR: five 0-10 items, one per page. The participant points a controller
/// ray at a button (it lights up) and pulls the trigger. Back returns to the previous question, Next is
/// enabled once the question is answered. With the controllers put down, looking at a button and pinching
/// thumb and index finger works instead.
/// </summary>
[Serializable]
public class VrQuestionnaire
{
    [Serializable]
    public struct Item
    {
        public string key;      // CSV column name
        public string prompt;   // text shown to the participant
        public string low, high; // anchors for 0 and 10
    }

    public Item[] items { get; private set; } = new Item[]
    {
        new Item { key = "arm_fatigue_now", prompt = "How tired does your right arm feel right now?",
                   low = "not at all tired", high = "extremely tired" },
        new Item { key = "sensation_strength_avg", prompt = "On average, how strong was the sensation from the device during the paths in this block?",
                   low = "no sensation", high = "extremely strong" },
        new Item { key = "unpleasantness_avg", prompt = "On average, how unpleasant was that sensation during the paths in this block?",
                   low = "not at all unpleasant", high = "extremely unpleasant" },
        new Item { key = "pain_peak", prompt = "At its strongest, how painful was that sensation during the paths in this block?",
                   low = "no pain", high = "worst pain imaginable" },
        new Item { key = "movement_worry", prompt = "During the paths in this block, how worried were you that moving your arm might feel uncomfortable?",
                   low = "not at all worried", high = "extremely worried" },
    };

    // Dry pilot has no stimulation or sensation ratings. Both fatigue items are repeated.
    public void UsePilotItems(bool right)
    {
        items = new[] { items[0], new Item {
            key = "shoulder_fatigue_now",
            prompt = $"How tired does your {(right ? "right" : "left")} shoulder feel right now?",
            low = "not at all tired", high = "extremely tired"
        }};
    }

    public int[] Values { get; private set; }
    public bool[] Touched { get; private set; }
    public int Current { get; private set; }
    public bool Done { get; private set; }
    public float StartedAt { get; private set; }

    private const int BackButton = 11, NextButton = 12;
    private static readonly Color Idle = new Color(0.22f, 0.26f, 0.3f), Hover = new Color(0.95f, 0.75f, 0.2f),
                                  Chosen = new Color(0.1f, 0.65f, 0.45f), Disabled = new Color(0.12f, 0.13f, 0.15f);

    private Canvas canvas;
    private Text question, anchors, instruction;
    private LineRenderer rayLine;
    private readonly List<Image> buttons = new List<Image>();
    private Text nextLabel;
    private XRHandSubsystem hands;
    private bool pinching;
    private float readyAt;

    public void Begin(bool fatigueOnly, bool rightArm)
    {
        items[0].prompt = rightArm ? "How tired does your right arm feel right now?"
                                   : "How tired does your left arm feel right now?";
        Values = new int[fatigueOnly ? 1 : items.Length];
        Touched = new bool[Values.Length];
        Current = 0;
        Done = false;
        StartedAt = Time.unscaledTime;
        pinching = true; // ignore a pinch or trigger already held when the questionnaire opens
        readyAt = 0;
        if (canvas != null) UnityEngine.Object.Destroy(canvas.gameObject);
        canvas = null;
    }

    public void SetVisible(bool visible)
    {
        if (canvas != null) canvas.enabled = visible;
        if (!visible && rayLine != null) rayLine.enabled = false;
    }

    private static bool Held(bool left)
    {
        var controller = left ? OVRInput.Controller.LTouch : OVRInput.Controller.RTouch;
        if (!OVRInput.GetControllerPositionTracked(controller)) return false;
        return OVRInput.GetControllerIsInHandState(left ? OVRInput.Hand.HandLeft : OVRInput.Hand.HandRight)
               != OVRInput.ControllerInHandState.ControllerNotInHand;
    }

    /// <summary>Call once per frame while open. left = the hand not on the stimulated arm is the left one.
    /// leftAnchor / rightAnchor are the controller transforms.</summary>
    public void Tick(Transform head, Transform leftAnchor, Transform rightAnchor, bool left)
    {
        if (Done || Values == null) return;
        if (canvas == null) Build(head);
        canvas.enabled = true;

        // The answering controller points the ray; without a held controller the head points and a pinch presses.
        bool useController = Held(left) || Held(!left);
        bool pointLeft = Held(left) ? left : !left;
        Transform pointer = pointLeft ? leftAnchor : rightAnchor;
        Vector3 origin = useController ? pointer.position : head.position;
        Vector3 direction = useController ? pointer.forward : head.forward;
        instruction.text = useController ? "Point the controller at a button and pull the trigger."
                                         : "Look at a button, then pinch thumb and index finger.";

        // Which button is being pointed at?
        int hover = -1;
        var plane = new Plane(canvas.transform.forward, canvas.transform.position);
        var ray = new Ray(origin, direction);
        Vector3 end = origin + direction * 2f;
        if (plane.Raycast(ray, out float distance))
        {
            Vector3 hit = ray.GetPoint(distance);
            end = hit;
            for (int i = 0; i < buttons.Count; i++)
            {
                var rt = buttons[i].rectTransform;
                if (rt.rect.Contains((Vector2)rt.InverseTransformPoint(hit))) { hover = i; break; }
            }
        }
        if (hover == BackButton && Current == 0) hover = -1;
        if (hover == NextButton && !Touched[Current]) hover = -1;

        rayLine.enabled = useController;
        if (useController) { rayLine.SetPosition(0, origin); rayLine.SetPosition(1, end); }
        bool pressed = useController
            ? OVRInput.GetDown(OVRInput.Button.PrimaryIndexTrigger, pointLeft ? OVRInput.Controller.LTouch : OVRInput.Controller.RTouch)
            : Pinched(left);
        if (pressed && hover >= 0 && Time.unscaledTime >= readyAt)
        {
            readyAt = Time.unscaledTime + 0.3f;
            if (hover == BackButton) Current--;
            else if (hover == NextButton)
            {
                if (Current < Values.Length - 1) Current++;
                else Done = true;
            }
            else { Values[Current] = hover; Touched[Current] = true; }
        }

        string note = items.Length > 2 && Current >= 1 && Current <= 3 ? "    Paths only. If you felt nothing, select 0." : "";
        question.text = $"{Current + 1} / {Values.Length}{note}\n{items[Current].prompt}";
        anchors.text = $"0 = {items[Current].low}          10 = {items[Current].high}";
        nextLabel.text = Current == Values.Length - 1 ? "Finish" : "Next";
        for (int i = 0; i < buttons.Count; i++)
        {
            bool off = (i == BackButton && Current == 0) || (i == NextButton && !Touched[Current]);
            bool chosen = i <= 10 && Touched[Current] && Values[Current] == i;
            buttons[i].color = off ? Disabled : chosen ? Chosen : i == hover ? Hover : Idle;
        }
        if (Done) SetVisible(false);
    }

    /// <summary>True on the frame a pinch (or trigger) starts.</summary>
    private bool Pinched(bool left)
    {
        if (hands == null || !hands.running)
        {
            var list = new List<XRHandSubsystem>();
            SubsystemManager.GetSubsystems(list);
            hands = list.Find(h => h.running);
        }
        bool now = OVRInput.Get(OVRInput.Button.PrimaryIndexTrigger, left ? OVRInput.Controller.LTouch : OVRInput.Controller.RTouch);
        if (hands != null)
        {
            var hand = left ? hands.leftHand : hands.rightHand;
            if (hand.isTracked && hand.GetJoint(XRHandJointID.ThumbTip).TryGetPose(out Pose thumb) &&
                hand.GetJoint(XRHandJointID.IndexTip).TryGetPose(out Pose index))
                now |= Vector3.Distance(thumb.position, index.position) < (pinching ? 0.035f : 0.02f);
        }
        bool started = now && !pinching;
        pinching = now;
        return started;
    }

    private void Build(Transform head)
    {
        var go = new GameObject("Questionnaire", typeof(RectTransform), typeof(Canvas));
        canvas = go.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        canvas.sortingOrder = 95;
        var root = (RectTransform)go.transform;
        root.sizeDelta = new Vector2(1040, 520);
        Vector3 forward = head.forward; forward.y = 0;
        forward = forward.sqrMagnitude > 1e-4f ? forward.normalized : Vector3.forward;
        root.position = head.position + forward * 1.2f + Vector3.down * 0.05f;
        root.rotation = Quaternion.LookRotation(forward);
        root.localScale = Vector3.one * 0.001f;

        Box(root, "Background", Vector2.zero, root.sizeDelta, new Color(0f, 0f, 0f, 0.8f));
        question = Label(root, new Vector2(0, 160), new Vector2(980, 164), 29);
        anchors = Label(root, new Vector2(0, -50), new Vector2(960, 40), 22);
        buttons.Clear();
        for (int v = 0; v <= 10; v++)
        {
            var cell = Box(root, "Value " + v, new Vector2((v - 5) * 90, 25), new Vector2(82, 82), Idle);
            Label(cell.rectTransform, Vector2.zero, new Vector2(82, 82), 34).text = v.ToString();
            buttons.Add(cell);
        }
        var back = Box(root, "Back", new Vector2(-300, -170), new Vector2(260, 100), Idle);
        Label(back.rectTransform, Vector2.zero, new Vector2(260, 100), 34).text = "Back";
        buttons.Add(back);
        var next = Box(root, "Next", new Vector2(300, -170), new Vector2(260, 100), Idle);
        nextLabel = Label(next.rectTransform, Vector2.zero, new Vector2(260, 100), 34);
        buttons.Add(next);
        instruction = Label(root, new Vector2(0, -240), new Vector2(960, 36), 20);
        var rayGo = new GameObject("Questionnaire ray");
        rayGo.transform.SetParent(canvas.transform, false);
        rayLine = rayGo.AddComponent<LineRenderer>();
        rayLine.useWorldSpace = true;
        rayLine.positionCount = 2;
        rayLine.startWidth = rayLine.endWidth = 0.004f;
        rayLine.sharedMaterial = ElbowStudySession.MakeMaterial(new Color(0.4f, 0.8f, 1f), false);
        rayLine.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        rayLine.enabled = false;
    }

    private static Image Box(RectTransform parent, string name, Vector2 position, Vector2 size, Color color)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(Image));
        go.transform.SetParent(parent, false);
        var rt = (RectTransform)go.transform;
        rt.anchoredPosition = position;
        rt.sizeDelta = size;
        var image = go.GetComponent<Image>();
        image.color = color;
        return image;
    }

    private static Text Label(RectTransform parent, Vector2 position, Vector2 size, int fontSize)
    {
        var go = new GameObject("Label", typeof(RectTransform), typeof(Text));
        go.transform.SetParent(parent, false);
        var rt = (RectTransform)go.transform;
        rt.anchoredPosition = position;
        rt.sizeDelta = size;
        var text = go.GetComponent<Text>();
        text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        text.fontSize = fontSize;
        text.color = Color.white;
        text.alignment = TextAnchor.MiddleCenter;
        return text;
    }
}
