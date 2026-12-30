using System;
using UnityEngine;

namespace Dhampir;

/// Unity component that calls the frame loop. PrefabCollectionSystem stops updating before it is ready,
/// so readiness is polled per frame instead of patched.
public class Driver : MonoBehaviour
{
    internal static Action Frame, Late;

    public Driver(IntPtr ptr) : base(ptr) { }

    private void Update() => Frame?.Invoke();
    private void LateUpdate() => Late?.Invoke(); // after the game's animators have posed their models
}
