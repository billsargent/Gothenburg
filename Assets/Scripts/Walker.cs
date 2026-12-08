using UnityEngine;
using UnityEngine.InputSystem;

/// First-person walker. WASD/arrows, Shift to run, Space to jump, mouse to look, V toggles free flight for scouting.
[RequireComponent(typeof(CharacterController))]
public class Walker : MonoBehaviour {
    public Camera cam; public bool frozen, indoors;
    public float walk = 1.6f, run = 5.5f, flySpeed = 30f;
    public bool Flying { get; private set; }
    CharacterController cc; float yaw, pitch, vy;

    void Awake() { cc = GetComponent<CharacterController>(); yaw = transform.eulerAngles.y; }

    /// The origin moved (Origin.Move).
    public void Shift(Vector3 d) { cc.enabled = false; transform.position -= d; cc.enabled = true; }

    public void Teleport(Vector3 p, float face) {
        cc.enabled = false; transform.position = p; cc.enabled = true; yaw = face; pitch = 0; vy = 0;
        transform.rotation = Quaternion.Euler(0, yaw, 0);
    }

    void Update() {
        Controls.Track();
        var kb = Keyboard.current; var mouse = Mouse.current; var pad = Gamepad.current;
        if (kb != null && kb.escapeKey.wasPressedThisFrame) Cursor.lockState = CursorLockMode.None;
        if (mouse != null && mouse.leftButton.wasPressedThisFrame && GUIUtility.hotControl == 0) Cursor.lockState = CursorLockMode.Locked;
        if (frozen) return;
        if (kb != null && kb.vKey.wasPressedThisFrame) { Flying = !Flying; vy = 0; }

        Vector2 look = Vector2.zero;
        if (mouse != null && Cursor.lockState == CursorLockMode.Locked) look += mouse.delta.ReadValue() * .08f;
        if (pad != null) look += pad.rightStick.ReadValue() * 140f * Time.deltaTime;
        yaw += look.x; pitch = Mathf.Clamp(pitch - look.y * (Controls.InvertY ? -1 : 1), -85, 85);
        transform.rotation = Quaternion.Euler(0, yaw, 0); cam.transform.localRotation = Quaternion.Euler(pitch, 0, 0);

        var mv = Controls.Move(); if (pad != null) mv += pad.leftStick.ReadValue(); mv = Vector2.ClampMagnitude(mv, 1);
        bool fast = Controls.Held(Act.Run);
        if (Flying) {
            var dir = cam.transform.forward * mv.y + cam.transform.right * mv.x;
            if (kb != null && kb.spaceKey.isPressed) dir += Vector3.up; if (kb != null && kb.leftCtrlKey.isPressed) dir -= Vector3.up;
            float sp = flySpeed * (fast ? 3 : 1);
            cc.enabled = false; transform.position += dir * sp * Time.deltaTime; cc.enabled = true;
            return;
        }
        var v = (transform.forward * mv.y + transform.right * mv.x) * (fast ? run : walk);
        if (cc.isGrounded) { vy = -1; if (Controls.Down(Act.Jump)) vy = 4.2f; } else vy -= 9.81f * Time.deltaTime;
        v.y = vy; cc.Move(v * Time.deltaTime);
        var here = transform.position; float g = Ground.Land(here.x, here.z);
        if (!indoors && here.y < g - 6) { Teleport(GbgWorld.FindGround(here), yaw); return; } // fell through the world: put back on the ground
        // in the water: swim at the surface, head above it, rather than sink to the bed (a tunnel under the river
        // has its road just below, so nothing happens there)
        const float Swim = TileBuilder.WaterY - 1.3f;
        if (!indoors && here.y < Swim + .05f && Ground.At(here.x, here.z) < .2f
            && !(Physics.Raycast(here + Vector3.up * .5f, Vector3.down, out var hit, 2.5f) && hit.collider.name != "terrain")) {
            // swimming into a quay or the bank: climb out onto it
            if ((cc.collisionFlags & CollisionFlags.Sides) != 0 && mv.sqrMagnitude > .1f) { Teleport(GbgWorld.FindGround(here + transform.forward * 1.5f), yaw); return; }
            cc.enabled = false; transform.position = new Vector3(here.x, Swim, here.z); cc.enabled = true; vy = 0;
        }
    }
}
