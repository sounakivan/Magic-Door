namespace MagicDoor.Door.Keys
{
    /// <summary>
    /// Identifies which key type a KeyItem represents.
    /// Used by KeyAnchor for acceptance validation and by DoorStateMachine for reveal logic.
    /// </summary>
    public enum KeyType
    {
        Gold,
        Silver
    }
}
