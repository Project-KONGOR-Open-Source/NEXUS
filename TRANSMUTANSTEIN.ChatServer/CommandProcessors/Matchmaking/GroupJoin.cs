namespace TRANSMUTANSTEIN.ChatServer.CommandProcessors.Matchmaking;

[ChatCommand(ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_JOIN)]
public class GroupJoin(MerrickContext merrick, MatchLockService matchLockService) : IAsynchronousCommandProcessor<ClientChatSession>
{
    public async Task Process(ClientChatSession session, ChatBuffer buffer)
    {
        GroupJoinRequestData requestData = new (buffer);

        if (await matchLockService.Enforce(session, matchmaking: true))
            return;

        // A Player Can Accept An Invite Long After It Was Sent, When Its Issuer Is In No Group Any More
        if (MatchmakingService.GetMatchmakingGroup(requestData.InviteIssuerName) is not { } group)
        {
            MatchmakingGroup.RefuseJoin(session, ChatProtocol.TMMFailedToJoinReason.TMMFTJR_GROUP_DISBANDED);

            return;
        }

        await group.Join(session, merrick);
    }
}

file class GroupJoinRequestData
{
    public byte[] CommandBytes { get; init; }

    public string ClientVersion { get; init; }

    public string InviteIssuerName { get; init; }

    public GroupJoinRequestData(ChatBuffer buffer)
    {
        CommandBytes = buffer.ReadCommandBytes();
        ClientVersion = buffer.ReadString();
        InviteIssuerName = buffer.ReadString();
    }
}
