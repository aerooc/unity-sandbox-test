using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>First-person mozgás: séta, körbenézés, ugrás, guggolás.</summary>
[RequireComponent(typeof(CharacterController))]
public class PlayerController : MonoBehaviour
{
    [Header("Referenciák")]
    [SerializeField] private Transform cameraTransform;

    [Header("Mozgás")]
    [SerializeField] private float walkSpeed = 4.5f;      // m/s
    [SerializeField] private float crouchSpeed = 2f;      // m/s
    [SerializeField] private float jumpHeight = 1.1f;     // m
    [SerializeField] private float gravity = -9.81f;      // m/s²

    [Header("Kamera")]
    [SerializeField] private float mouseSensitivity = 0.1f; // fok / egérpixel
    [SerializeField] private float maxPitch = 89f;

    [Header("Guggolás")]
    [SerializeField] private float standingHeight = 1.8f;
    [SerializeField] private float crouchingHeight = 1.1f;
    [SerializeField] private float eyeOffset = 0.15f;       // szem a kapszula teteje alatt
    [SerializeField] private float crouchSmoothTime = 0.08f;
    [SerializeField] private LayerMask obstacleMask = ~0;

    private CharacterController controller;
    private float footOffset;       // a talp helyi Y koordinátája
    private float verticalVelocity;
    private float pitch;
    private float heightVelocity;   // a SmoothDamp belső állapota
    private bool isCrouching;

    private void Awake()
    {
        controller = GetComponent<CharacterController>();
        if (cameraTransform == null)
            cameraTransform = GetComponentInChildren<Camera>().transform;

        // A talp helyben marad, a kapszula csak felülről rövidül.
        footOffset = controller.center.y - controller.height * 0.5f;
        controller.minMoveDistance = 0f; // megbízhatóbb isGrounded magas FPS-nél
        ApplyHeight(standingHeight);
    }

    private void Start() => SetCursorLocked(true);

    private void Update()
    {
        Keyboard keyboard = Keyboard.current;
        Mouse mouse = Mouse.current;
        if (keyboard == null || mouse == null) return;

        HandleCursor(keyboard, mouse);
        HandleLook(mouse);
        HandleCrouch(keyboard);
        HandleMovement(keyboard);
    }

    private void HandleCursor(Keyboard keyboard, Mouse mouse)
    {
        if (keyboard.escapeKey.wasPressedThisFrame) SetCursorLocked(false);
        else if (mouse.leftButton.wasPressedThisFrame) SetCursorLocked(true);
    }

    private static void SetCursorLocked(bool locked)
    {
        Cursor.lockState = locked ? CursorLockMode.Locked : CursorLockMode.None;
        Cursor.visible = !locked;
    }

    private void HandleLook(Mouse mouse)
    {
        if (Cursor.lockState != CursorLockMode.Locked) return;

        // Az egér delta már képkockánkénti érték, nem kell Time.deltaTime.
        Vector2 delta = mouse.delta.ReadValue() * mouseSensitivity;
        transform.Rotate(0f, delta.x, 0f);
        pitch = Mathf.Clamp(pitch - delta.y, -maxPitch, maxPitch);
        cameraTransform.localRotation = Quaternion.Euler(pitch, 0f, 0f);
    }

    private void HandleCrouch(Keyboard keyboard)
    {
        bool crouchHeld = keyboard.leftCtrlKey.isPressed || keyboard.cKey.isPressed;

        // Felállni csak akkor lehet, ha van hely a fej felett.
        isCrouching = crouchHeld || (isCrouching && !CanStand());

        float target = isCrouching ? crouchingHeight : standingHeight;
        ApplyHeight(Mathf.SmoothDamp(controller.height, target, ref heightVelocity, crouchSmoothTime));
    }

    private bool CanStand()
    {
        // Az alsó gömbtől felfelé söpör az álló magasságig. A saját collidert
        // nem találja el, mert a SphereCast a kezdetben átfedett elemeket kihagyja.
        float radius = controller.radius * 0.95f;
        Vector3 origin = transform.position + Vector3.up * (footOffset + controller.radius);
        float distance = standingHeight - controller.radius - radius + controller.skinWidth;

        return !Physics.SphereCast(origin, radius, Vector3.up, out _, distance,
            obstacleMask, QueryTriggerInteraction.Ignore);
    }

    private void ApplyHeight(float height)
    {
        controller.height = height;
        controller.center = new Vector3(controller.center.x, footOffset + height * 0.5f, controller.center.z);

        Vector3 cameraPosition = cameraTransform.localPosition;
        cameraPosition.y = footOffset + height - eyeOffset;
        cameraTransform.localPosition = cameraPosition;
    }

    private void HandleMovement(Keyboard keyboard)
    {
        float x = (keyboard.dKey.isPressed ? 1f : 0f) - (keyboard.aKey.isPressed ? 1f : 0f);
        float z = (keyboard.wKey.isPressed ? 1f : 0f) - (keyboard.sKey.isPressed ? 1f : 0f);
        // Átlósan se legyen gyorsabb.
        Vector3 direction = Vector3.ClampMagnitude(transform.right * x + transform.forward * z, 1f);
        float speed = isCrouching ? crouchSpeed : walkSpeed;

        bool grounded = controller.isGrounded;
        if (grounded && verticalVelocity < 0f)
            verticalVelocity = -2f; // enyhén a talajhoz nyomja

        if (grounded && !isCrouching && keyboard.spaceKey.wasPressedThisFrame)
            verticalVelocity = Mathf.Sqrt(-2f * gravity * jumpHeight);

        verticalVelocity += gravity * Time.deltaTime;

        Vector3 velocity = direction * speed + Vector3.up * verticalVelocity;
        CollisionFlags flags = controller.Move(velocity * Time.deltaTime);

        // Ha beverte a fejét, azonnal induljon lefelé.
        if ((flags & CollisionFlags.Above) != 0 && verticalVelocity > 0f)
            verticalVelocity = 0f;
    }
}
