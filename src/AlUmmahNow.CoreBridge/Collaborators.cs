namespace AlUmmahNow.CoreBridge
{
    /// <summary>
    /// A channel credited on another channel's video or recording, in the order that channel chose (shared-types
    /// <c>VideoCollaborator</c>). The count comes with the item's own page only.
    /// </summary>
    public sealed class Collaborator
    {
        public Collaborator(string id, LocalizedText name, string? handle = null, string? avatarUrl = null, bool isVerified = false, long? subscribers = null)
        {
            Id = id;
            Name = name;
            Handle = handle;
            AvatarUrl = avatarUrl;
            IsVerified = isVerified;
            Subscribers = subscribers;
        }

        public string Id { get; }
        public LocalizedText Name { get; }
        public string? Handle { get; }
        public string? AvatarUrl { get; }
        public bool IsVerified { get; }
        public long? Subscribers { get; }
    }
}
