namespace Obsidian.API.AI;

/// <summary>
/// A mob's raw controls, consumed on its AI tick. Use on the level's tick; navigation and goals can overwrite them.
/// These requests neither search for paths nor acquire goal controls.
/// </summary>
public interface IMobControls
{
    /// <summary>Requests a head turn toward a position, limited by yaw and pitch changes in degrees.</summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// A position component isn't finite, or a turn limit is negative or isn't finite. The queued request is kept.
    /// </exception>
    void LookAt(VectorD position, float maxYawChange = 10, float maxPitchChange = 40);

    /// <summary>Requests a head turn toward the entity's eyes using the default turn limits.</summary>
    void LookAt(IEntity entity);

    /// <summary>Requests a jump, consumed by the mob's next applicable travel step.</summary>
    void Jump();

    /// <summary>Requests direct movement toward a position for the next control tick, scaling movement speed.</summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// A position component isn't finite, or the speed is negative or isn't finite. The queued request is kept.
    /// </exception>
    void MoveTo(VectorD position, float speed = 1);

    /// <summary>Requests forward and sideways input relative to the mob's yaw for the next control tick.</summary>
    /// <exception cref="ArgumentOutOfRangeException">An input isn't finite. The queued request is kept.</exception>
    void Strafe(float forward, float sideways);
}
