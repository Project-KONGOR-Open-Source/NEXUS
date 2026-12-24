namespace TRANSMUTANSTEIN.ChatServer.Attributes;

/// <summary>
///     Marks a chat command whose payload holds a secret, such as a session cookie or a password, so that the payload is left out of the log.
/// </summary>
[AttributeUsage(AttributeTargets.Class)]
public class CarriesSecretAttribute : Attribute;
