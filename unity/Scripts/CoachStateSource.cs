// CoachStateSource.cs
// Anything that produces a CoachState: the mock driver, a replay of a
// recorded session, or the live coach on the glasses. The display only ever
// talks to this, so swapping sources is one Inspector field.

using UnityEngine;

public abstract class CoachStateSource : MonoBehaviour
{
    public CoachState State { get; protected set; } = new CoachState();
}
