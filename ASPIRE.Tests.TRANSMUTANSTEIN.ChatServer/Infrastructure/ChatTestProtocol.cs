namespace ASPIRE.Tests.TRANSMUTANSTEIN.ChatServer.Infrastructure;

/// <summary>
///     Helpers for speaking the chat wire protocol from integration tests: length-prefix framing, reading responses, building handshake packets, and waiting on connection state.
/// </summary>
internal static class ChatTestProtocol
{
    /// <summary>
    ///     The game client version which the matchmaking requests carry, which is the version that the client handshake reports.
    /// </summary>
    private const string ClientVersion = Distributions.Version;

    /// <summary>
    ///     Wraps a buffer in the chat protocol's little-endian 2-byte length prefix and writes it to the stream.
    /// </summary>
    public static async Task WriteFrame(NetworkStream stream, ChatBuffer buffer)
    {
        byte[] body = buffer.Data[..(int) buffer.Size];
        byte[] frame = new byte[2 + body.Length];

        BitConverter.GetBytes((ushort) body.Length).CopyTo(frame, 0);

        body.CopyTo(frame, 2);

        await stream.WriteAsync(frame);
    }

    /// <summary>
    ///     Reads one length-prefixed frame and returns its payload (the command identifier followed by the command body).
    /// </summary>
    public static async Task<byte[]> ReadFramePayload(NetworkStream stream, CancellationToken cancellationToken)
    {
        byte[] header = await ReadExactly(stream, 2, cancellationToken);
        ushort length = BitConverter.ToUInt16(header, 0);

        return await ReadExactly(stream, length, cancellationToken);
    }

    /// <summary>
    ///     Reads one length-prefixed frame and returns the command identifier from the front of its payload.
    /// </summary>
    public static async Task<ushort> ReadCommand(NetworkStream stream, CancellationToken cancellationToken)
        => BitConverter.ToUInt16(await ReadFramePayload(stream, cancellationToken), 0);

    /// <summary>
    ///     Reads frames until a remote command frame carrying the expected command text is seen, returning the session cookie with which it is signed, or <see langword="null"/> if the connection closed or the timeout elapsed first.
    /// </summary>
    public static async Task<string?> ReadUntilRemoteCommand(NetworkStream stream, string expectedCommand, TimeSpan timeout)
    {
        using CancellationTokenSource cancellation = new (timeout);

        try
        {
            while (true)
            {
                ChatBuffer frame = new (await ReadFramePayload(stream, cancellation.Token));

                ushort command = BitConverter.ToUInt16(frame.ReadCommandBytes(), 0);

                if (command != ChatProtocol.ChatServerToGameServer.NET_CHAT_GS_REMOTE_COMMAND)
                    continue;

                string sessionCookie = frame.ReadString(); // Session Cookie
                string remoteCommand = frame.ReadString(); // Command Text

                if (remoteCommand.Equals(expectedCommand, StringComparison.Ordinal))
                    return sessionCookie;
            }
        }

        catch (OperationCanceledException) { return null; }

        catch (Exception exception) when (exception is IOException or SocketException or InvalidOperationException) { return null; }
    }

    /// <summary>
    ///     Reads frames and collects the text of every remote command frame up to the first one starting with "echo ", which the server always sends last, returning whatever was collected if the connection closes or the timeout elapses first.
    /// </summary>
    public static async Task<List<string>> ReadRemoteCommandsUntilEcho(NetworkStream stream, TimeSpan timeout)
    {
        List<string> remoteCommands = [];

        using CancellationTokenSource cancellation = new (timeout);

        try
        {
            while (true)
            {
                ChatBuffer frame = new (await ReadFramePayload(stream, cancellation.Token));

                ushort command = BitConverter.ToUInt16(frame.ReadCommandBytes(), 0);

                if (command != ChatProtocol.ChatServerToGameServer.NET_CHAT_GS_REMOTE_COMMAND)
                    continue;

                frame.ReadString();                        // Session Cookie

                string remoteCommand = frame.ReadString(); // Command Text

                remoteCommands.Add(remoteCommand);

                if (remoteCommand.StartsWith("echo ", StringComparison.Ordinal))
                    return remoteCommands;
            }
        }

        catch (OperationCanceledException) { return remoteCommands; }

        catch (Exception exception) when (exception is IOException or SocketException or InvalidOperationException) { return remoteCommands; }
    }

    /// <summary>
    ///     Reads frames until one carrying the expected command identifier is seen, returning that frame positioned immediately after the command bytes so the caller can read its fields, or <see langword="null"/> if the connection closed or the timeout elapsed first.
    /// </summary>
    public static async Task<ChatBuffer?> ReadUntilCommand(NetworkStream stream, ushort expectedCommand, TimeSpan timeout)
    {
        using CancellationTokenSource cancellation = new (timeout);

        try
        {
            while (true)
            {
                ChatBuffer frame = new (await ReadFramePayload(stream, cancellation.Token));

                ushort command = BitConverter.ToUInt16(frame.ReadCommandBytes(), 0);

                if (command == expectedCommand)
                    return frame;
            }
        }

        catch (OperationCanceledException) { return null; }

        catch (Exception exception) when (exception is IOException or SocketException or InvalidOperationException) { return null; }
    }

    /// <summary>
    ///     Reads every frame in order, up to and including the first one carrying the final command, and returns the command and the frame positioned immediately after the command bytes for each, or those read before the connection closed or the timeout elapsed.
    /// </summary>
    public static async Task<List<(ushort Command, ChatBuffer Frame)>> ReadCommandsUntil(NetworkStream stream, ushort finalCommand, TimeSpan timeout)
    {
        List<(ushort Command, ChatBuffer Frame)> frames = [];

        using CancellationTokenSource cancellation = new (timeout);

        try
        {
            while (true)
            {
                ChatBuffer frame = new (await ReadFramePayload(stream, cancellation.Token));

                ushort command = BitConverter.ToUInt16(frame.ReadCommandBytes(), 0);

                frames.Add((command, frame));

                if (command == finalCommand)
                    return frames;
            }
        }

        catch (OperationCanceledException) { return frames; }

        catch (Exception exception) when (exception is IOException or SocketException or InvalidOperationException) { return frames; }
    }

    /// <summary>
    ///     Reads frames until a notice arrives, returning its sender name and message, or <see langword="null"/> if the connection closed or the timeout elapsed first.
    /// </summary>
    public static async Task<(string SenderName, string Message)?> ReadNotice(NetworkStream stream, TimeSpan timeout)
        => await ReadUntilCommand(stream, ChatProtocol.Command.CHAT_CMD_MESSAGE_ALL, timeout) is { } frame ? ParseNotice(frame) : null;

    /// <summary>
    ///     Reads frames until an "AUTO_MATCH_CONNECT" arrives, returning its fields, or <see langword="null"/> if the connection closed or the timeout elapsed first.
    /// </summary>
    public static async Task<(byte ArrangedMatchType, int MatchID, string Address, short Port, int RandomInteger)?> ReadAutoMatchConnect(NetworkStream stream, TimeSpan timeout)
        => await ReadUntilCommand(stream, ChatProtocol.Command.CHAT_CMD_AUTO_MATCH_CONNECT, timeout) is { } frame ? ParseAutoMatchConnect(frame) : null;

    /// <summary>
    ///     Reads frames until a matchmaking failure reply arrives, returning its reason and the number of bytes which follow it, or <see langword="null"/> if the connection closed or the timeout elapsed first.
    /// </summary>
    public static async Task<(ChatProtocol.TMMFailedToJoinReason Reason, long BytesAfterReason)?> ReadMatchmakingFailure(NetworkStream stream, TimeSpan timeout)
        => await ReadUntilCommand(stream, ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_FAILED_TO_JOIN, timeout) is { } frame ? ParseMatchmakingFailure(frame) : null;

    /// <summary>
    ///     Reads the sender name and message of a notice frame which is positioned immediately after its command bytes.
    /// </summary>
    public static (string SenderName, string Message) ParseNotice(ChatBuffer frame)
        => (frame.ReadString(), frame.ReadString());

    /// <summary>
    ///     Reads the fields of an "AUTO_MATCH_CONNECT" frame which is positioned immediately after its command bytes.
    ///     The random integer is -1 for a reminder.
    /// </summary>
    public static (byte ArrangedMatchType, int MatchID, string Address, short Port, int RandomInteger) ParseAutoMatchConnect(ChatBuffer frame)
        => (frame.ReadInt8(), frame.ReadInt32(), frame.ReadString(), frame.ReadInt16(), frame.ReadInt32());

    /// <summary>
    ///     Reads the reason of a matchmaking failure reply which is positioned immediately after its command bytes, and counts the bytes which follow it, which the game client reads only for some reasons.
    /// </summary>
    public static (ChatProtocol.TMMFailedToJoinReason Reason, long BytesAfterReason) ParseMatchmakingFailure(ChatBuffer frame)
    {
        ChatProtocol.TMMFailedToJoinReason reason = (ChatProtocol.TMMFailedToJoinReason) frame.ReadInt8();

        return (reason, frame.Size - frame.Offset);
    }

    /// <summary>
    ///     Reads the members' account IDs from the state of a channel, which its joining member gets, and which is positioned immediately after its command bytes.
    /// </summary>
    public static List<int> ParseChannelStateMembers(ChatBuffer frame)
        => [.. ParseChannelState(frame).Members.Select(member => member.AccountID)];

    /// <summary>
    ///     Reads the administrators with their levels, and the members with their accounts' flags, from the state of a channel, which is positioned immediately after its command bytes.
    /// </summary>
    public static (List<(int AccountID, ChatProtocol.AdminLevel Level)> Administrators, List<(int AccountID, ChatProtocol.ChatClientType Flags)> Members) ParseChannelState(ChatBuffer frame)
    {
        frame.ReadString(); // Channel Name
        frame.ReadInt32();  // Channel ID
        frame.ReadInt8();   // Channel Flags
        frame.ReadString(); // Channel Topic

        int administratorCount = frame.ReadInt32();

        List<(int AccountID, ChatProtocol.AdminLevel Level)> administrators = [];

        for (int index = 0; index < administratorCount; index++)
            administrators.Add((frame.ReadInt32(), (ChatProtocol.AdminLevel) frame.ReadInt8()));

        int memberCount = frame.ReadInt32();

        List<(int AccountID, ChatProtocol.ChatClientType Flags)> members = [];

        for (int index = 0; index < memberCount; index++)
        {
            frame.ReadString(); // Member Account Name

            int accountID = frame.ReadInt32();

            frame.ReadInt8();   // Connection Status

            members.Add((accountID, (ChatProtocol.ChatClientType) frame.ReadInt8()));

            frame.ReadString(); // Chat Symbol
            frame.ReadString(); // Name Colour
            frame.ReadString(); // Account Icon
            frame.ReadInt32();  // Ascension Level
        }

        return (administrators, members);
    }

    /// <summary>
    ///     Reads whether each member is ready from a group update which is positioned immediately after its command bytes.
    /// </summary>
    public static List<bool> ParseGroupUpdateReadiness(ChatBuffer frame)
        => [.. ParseGroupUpdateMembers(frame).Select(member => member.IsReady)];

    /// <summary>
    ///     Reads what a group update reports, whom it is about, how many members it counts, and whom it names as the leader, from an update which is positioned immediately after its command bytes.
    /// </summary>
    public static (ChatProtocol.TMMUpdateType UpdateType, int AccountID, byte MemberCount, int LeaderAccountID) ParseGroupUpdateSubject(ChatBuffer frame)
    {
        ChatProtocol.TMMUpdateType updateType = (ChatProtocol.TMMUpdateType) frame.ReadInt8();

        int accountID = frame.ReadInt32();

        byte memberCount = frame.ReadInt8();

        frame.ReadInt16(); // Average Group Rating

        return (updateType, accountID, memberCount, frame.ReadInt32());
    }

    /// <summary>
    ///     Reads each member's name, medals, leaderboard positions, and readiness from a group update which is positioned immediately after its command bytes, in the order in which the game client reads the update ("CChatManager::HandleTMMPlayerUpdates").
    ///     A partial group update carries no names, medals, or leaderboard positions, so they are <see langword="null"/> then.
    /// </summary>
    public static List<(string? AccountName, Rank? NormalMedal, Rank? CasualMedal, int? NormalLeaderboardPosition, int? CasualLeaderboardPosition, bool IsReady)> ParseGroupUpdateMembers(ChatBuffer frame)
    {
        ChatProtocol.TMMUpdateType updateType = (ChatProtocol.TMMUpdateType) frame.ReadInt8();

        frame.ReadInt32();  // Account ID

        byte memberCount = frame.ReadInt8();

        frame.ReadInt16();  // Average Group Rating
        frame.ReadInt32();  // Leader Account ID
        frame.ReadInt8();   // Arranged Match Type
        frame.ReadInt8();   // Game Type
        frame.ReadString(); // Map Name
        frame.ReadString(); // Game Modes
        frame.ReadString(); // Game Regions
        frame.ReadBool();   // Ranked
        frame.ReadInt8();   // Match Fidelity
        frame.ReadInt8();   // Bot Difficulty
        frame.ReadBool();   // Randomise Bots
        frame.ReadString(); // Country Restrictions
        frame.ReadString(); // Player Invitation Responses
        frame.ReadInt8();   // Team Size
        frame.ReadInt8();   // Group Type

        bool fullGroupUpdate = updateType is not ChatProtocol.TMMUpdateType.TMM_PARTIAL_GROUP_UPDATE;

        List<(string? AccountName, Rank? NormalMedal, Rank? CasualMedal, int? NormalLeaderboardPosition, int? CasualLeaderboardPosition, bool IsReady)> members = [];

        for (int index = 0; index < memberCount; index++)
        {
            string? accountName = null;
            Rank? normalMedal = null;
            Rank? casualMedal = null;
            int? normalLeaderboardPosition = null;
            int? casualLeaderboardPosition = null;

            if (fullGroupUpdate)
            {
                frame.ReadInt32();  // Account ID

                accountName = frame.ReadString();

                frame.ReadInt8();   // Group Slot

                normalMedal = (Rank) frame.ReadInt32();
                casualMedal = (Rank) frame.ReadInt32();
                normalLeaderboardPosition = frame.ReadInt32();
                casualLeaderboardPosition = frame.ReadInt32();

                frame.ReadBool();   // Eligible For Campaign
                frame.ReadInt16();  // Rating
            }

            frame.ReadInt8(); // Loading Percent

            members.Add((accountName, normalMedal, casualMedal, normalLeaderboardPosition, casualLeaderboardPosition, frame.ReadBool()));

            frame.ReadBool(); // In-Game Status

            if (fullGroupUpdate)
            {
                frame.ReadBool();   // Eligible For Matchmaking
                frame.ReadString(); // Chat Name Colour
                frame.ReadString(); // Account Icon
                frame.ReadString(); // Country
                frame.ReadBool();   // Game Mode Access Bool
                frame.ReadString(); // Game Mode Access String
            }
        }

        return members;
    }

    /// <summary>
    ///     Reads whether the recipient of a full group update is told that a member is their friend or clan member, by the member's name, from an update which is positioned immediately after its command bytes.
    /// </summary>
    public static Dictionary<string, bool> ParseGroupUpdateFriends(ChatBuffer frame)
    {
        List<string> accountNames = [.. ParseGroupUpdateMembers(frame).Select(member => member.AccountName).OfType<string>()];

        return accountNames.ToDictionary(accountName => accountName, _ => frame.ReadBool());
    }

    /// <summary>
    ///     Reads every frame which arrives within the period, and returns the messages of the match lock's notices and the random integers of the "AUTO_MATCH_CONNECT" frames among them, so that frames of either kind are counted however they interleave.
    ///     Notices from other senders are left out, because the chat server also sends notices about chat channels.
    /// </summary>
    public static async Task<(List<string> NoticeMessages, List<int> ConnectRandomIntegers)> ReadSendBackFrames(NetworkStream stream, TimeSpan period)
    {
        List<string> noticeMessages = [];
        List<int> connectRandomIntegers = [];

        using CancellationTokenSource cancellation = new (period);

        try
        {
            while (true)
            {
                ChatBuffer frame = new (await ReadFramePayload(stream, cancellation.Token));

                ushort command = BitConverter.ToUInt16(frame.ReadCommandBytes(), 0);

                if (command == ChatProtocol.Command.CHAT_CMD_MESSAGE_ALL && ParseNotice(frame) is { SenderName: MatchLockService.MessageSenderName } notice)
                    noticeMessages.Add(notice.Message);

                else if (command == ChatProtocol.Command.CHAT_CMD_AUTO_MATCH_CONNECT)
                    connectRandomIntegers.Add(ParseAutoMatchConnect(frame).RandomInteger);
            }
        }

        catch (OperationCanceledException) { }

        return (noticeMessages, connectRandomIntegers);
    }

    /// <summary>
    ///     Reads and discards from the stream until the peer closes the connection, returning whether it closed within the timeout.
    /// </summary>
    public static async Task<bool> WaitForClose(NetworkStream stream, TimeSpan timeout)
    {
        using CancellationTokenSource cancellation = new (timeout);

        byte[] scratch = new byte[256];

        try
        {
            while (true)
            {
                int read = await stream.ReadAsync(scratch, cancellation.Token);

                if (read is 0)
                    return true;
            }
        }

        catch (OperationCanceledException) { return false; }

        catch (Exception exception) when (exception is IOException or SocketException) { return true; }
    }

    /// <summary>
    ///     Polls a condition until it holds or the timeout elapses, returning whether it became true.
    /// </summary>
    public static Task<bool> WaitUntil(Func<bool> condition, TimeSpan timeout)
        => WaitUntil(() => Task.FromResult(condition()), timeout);

    /// <summary>
    ///     Polls an asynchronous condition until it holds or the timeout elapses, returning whether it became true.
    /// </summary>
    public static async Task<bool> WaitUntil(Func<Task<bool>> condition, TimeSpan timeout)
    {
        using CancellationTokenSource cancellation = new (timeout);

        while (cancellation.IsCancellationRequested is false)
        {
            if (await condition())
                return true;

            try { await Task.Delay(TimeSpan.FromMilliseconds(50), cancellation.Token); }

            catch (OperationCanceledException) { break; }
        }

        return await condition();
    }

    public static ChatBuffer BuildClientHandshake(int accountID, string cookie, string remoteIP, string authenticationHash, byte[]? clientVersion = null)
    {
        // The Distributions' Version By Default, So That A Lock-Step Version Change Needs No Test Changes
        byte[] version = clientVersion ?? [.. Distributions.Version.Split('.').Select(byte.Parse)];

        ChatBuffer buffer = new ();

        buffer.WriteCommand(ChatProtocol.ClientToChatServer.NET_CHAT_CL_CONNECT);
        buffer.WriteInt32(accountID);
        buffer.WriteString(cookie);
        buffer.WriteString(remoteIP);
        buffer.WriteString(authenticationHash);
        buffer.WriteInt32((int) ChatProtocol.CHAT_PROTOCOL_EXTERNAL_VERSION);
        buffer.WriteInt8(0);          // Operating System Identifier
        buffer.WriteInt8(0);          // Operating System Version Major
        buffer.WriteInt8(0);          // Operating System Version Minor
        buffer.WriteInt8(0);          // Operating System Version Patch
        buffer.WriteString("0");      // Operating System Build Code
        buffer.WriteString("x86_64"); // Operating System Architecture
        buffer.WriteInt8(version[0]); // Client Version Major
        buffer.WriteInt8(version[1]); // Client Version Minor
        buffer.WriteInt8(version[2]); // Client Version Patch
        buffer.WriteInt8(version[3]); // Client Version Revision
        buffer.WriteInt8(0);          // Crash Reporting Client State
        buffer.WriteInt8(0);          // Client Chat Mode State (Normal)
        buffer.WriteString("USE");    // Client Region
        buffer.WriteString("en");     // Client Language

        return buffer;
    }

    public static ChatBuffer BuildServerHandshake(int serverID, string cookie, int chatProtocolVersion = (int) ChatProtocol.CHAT_PROTOCOL_EXTERNAL_VERSION)
    {
        ChatBuffer buffer = new ();

        buffer.WriteCommand(ChatProtocol.GameServerToChatServer.NET_CHAT_GS_CONNECT);
        buffer.WriteInt32(serverID);
        buffer.WriteString(cookie);
        buffer.WriteInt32(chatProtocolVersion);

        return buffer;
    }

    public static ChatBuffer BuildServerDisconnect()
    {
        ChatBuffer buffer = new ();

        buffer.WriteCommand(ChatProtocol.GameServerToChatServer.NET_CHAT_GS_DISCONNECT);

        return buffer;
    }

    public static ChatBuffer BuildServerManagerHandshake(int serverManagerID, string cookie, int chatProtocolVersion = (int) ChatProtocol.CHAT_PROTOCOL_EXTERNAL_VERSION)
    {
        ChatBuffer buffer = new ();

        buffer.WriteCommand(ChatProtocol.ServerManagerToChatServer.NET_CHAT_SM_CONNECT);
        buffer.WriteInt32(serverManagerID);
        buffer.WriteString(cookie);
        buffer.WriteInt32(chatProtocolVersion);

        return buffer;
    }

    public static ChatBuffer BuildServerManagerDisconnect()
    {
        ChatBuffer buffer = new ();

        buffer.WriteCommand(ChatProtocol.ServerManagerToChatServer.NET_CHAT_SM_DISCONNECT);

        return buffer;
    }

    public static ChatBuffer BuildServerManagerStatus(int serverManagerID, bool drainingMatchServers)
    {
        ChatBuffer buffer = new ();

        buffer.WriteCommand(ChatProtocol.ServerManagerToChatServer.NET_CHAT_SM_STATUS);
        buffer.WriteInt32(serverManagerID);
        buffer.WriteString("TEST-HOST");           // Server Login
        buffer.WriteString("EU");                  // Location
        buffer.WriteString("TEST-MANAGER");        // Name
        buffer.WriteString(Distributions.Version); // Version
        buffer.WriteString("127.0.0.1");           // Address
        buffer.WriteInt16(1135);                   // Port
        buffer.WriteBool(drainingMatchServers);

        return buffer;
    }

    public static ChatBuffer BuildPing()
    {
        ChatBuffer buffer = new ();

        buffer.WriteCommand(ChatProtocol.Bidirectional.NET_CHAT_PING);

        return buffer;
    }

    public static ChatBuffer BuildAnnounceMatch(int correlationID, int matchID)
    {
        ChatBuffer buffer = new ();

        buffer.WriteCommand(ChatProtocol.GameServerToChatServer.NET_CHAT_GS_ANNOUNCE_MATCH);
        buffer.WriteInt32(correlationID);
        buffer.WriteInt32(0);       // Challenge
        buffer.WriteInt32(0);       // Group Count
        buffer.WriteInt32(matchID);

        return buffer;
    }

    public static ChatBuffer BuildMatchServerNotIdle(MatchType arrangedMatchType, int correlationID, params int[] groupIDs)
    {
        ChatBuffer buffer = new ();

        buffer.WriteCommand(ChatProtocol.GameServerToChatServer.NET_CHAT_GS_NOT_IDLE);
        buffer.WriteInt8((byte) arrangedMatchType);
        buffer.WriteInt32(correlationID);
        buffer.WriteInt32(0);               // Challenge
        buffer.WriteInt32(groupIDs.Length);

        foreach (int groupID in groupIDs)
            buffer.WriteInt32(groupID);

        return buffer;
    }

    public static ChatBuffer BuildMatchEnded(int matchupID)
    {
        ChatBuffer buffer = new ();

        buffer.WriteCommand(ChatProtocol.GameServerToChatServer.NET_CHAT_GS_MATCH_ENDED);
        buffer.WriteInt32(matchupID);
        buffer.WriteInt8((byte) ChatProtocol.MatchEndedReason.MATCH_ENDED_FINISHED);
        buffer.WriteInt8(1); // Winning Team
        buffer.WriteInt8(0); // Player Count

        return buffer;
    }

    public static ChatBuffer BuildAbandonMatch(bool failed)
    {
        ChatBuffer buffer = new ();

        buffer.WriteCommand(ChatProtocol.GameServerToChatServer.NET_CHAT_GS_ABANDON_MATCH);
        buffer.WriteBool(failed);

        return buffer;
    }

    public static ChatBuffer BuildMatchAborted(int matchupID)
    {
        ChatBuffer buffer = new ();

        buffer.WriteCommand(ChatProtocol.GameServerToChatServer.NET_CHAT_GS_MATCH_ABORTED);
        buffer.WriteInt32(matchupID);
        buffer.WriteInt8((byte) ChatProtocol.MatchAbortedReason.MATCH_ABORT_PLAYER_LEFT);

        return buffer;
    }

    public static ChatBuffer BuildReportLeaver(int accountID, int matchID)
    {
        ChatBuffer buffer = new ();

        buffer.WriteCommand(ChatProtocol.GameServerToChatServer.NET_CHAT_GS_REPORT_LEAVER);
        buffer.WriteInt32(accountID);
        buffer.WriteInt32(matchID);

        return buffer;
    }

    public static ChatBuffer BuildServerStatus(int serverID, ChatProtocol.ServerStatus status, string name)
    {
        ChatBuffer buffer = new ();

        buffer.WriteCommand(ChatProtocol.GameServerToChatServer.NET_CHAT_GS_STATUS);
        buffer.WriteInt32(serverID);
        buffer.WriteString("127.0.0.1");  // Address
        buffer.WriteInt16(11235);         // Port
        buffer.WriteString("EU");         // Location
        buffer.WriteString(name);         // Name
        buffer.WriteInt32(1);             // Slave ID
        buffer.WriteInt32(0);             // Match ID
        buffer.WriteInt8((byte) status);  // Status
        buffer.WriteInt8(0);              // Arranged Match Type
        buffer.WriteInt16(0);             // Flags
        buffer.WriteString(string.Empty); // Map Name
        buffer.WriteString(string.Empty); // Game Name
        buffer.WriteString(string.Empty); // Game Mode
        buffer.WriteInt8(0);              // Team Size
        buffer.WriteInt16(0);             // Minimum Rating
        buffer.WriteInt16(0);             // Maximum Rating
        buffer.WriteInt32(0);             // Current Game Time
        buffer.WriteInt32(0);             // Current Game Phase

        // The Legion And Hellbourne Team Information, Then The Information Of Ten Players
        for (int index = 0; index < 12; index++)
            buffer.WriteString(string.Empty);

        buffer.WriteInt32(0);             // Server Load
        buffer.WriteInt32(0);             // Long Server Frame Count
        buffer.WriteInt64(0);             // Free Physical Memory
        buffer.WriteInt64(0);             // Total Physical Memory
        buffer.WriteInt64(0);             // Drive Free Space
        buffer.WriteInt64(0);             // Drive Total Space
        buffer.WriteString(string.Empty); // Server Version
        buffer.WriteInt32(0);             // Client Count
        buffer.WriteFloat32(0);           // Load Average
        buffer.WriteString(string.Empty); // Host Name

        return buffer;
    }

    public static ChatBuffer BuildMatchIDResult(ChatProtocol.MatchIDResult result)
    {
        ChatBuffer buffer = new ();

        buffer.WriteCommand(ChatProtocol.GameServerToChatServer.NET_CHAT_GS_MATCH_ID_RESULT);
        buffer.WriteInt8((byte) result); // Result
        buffer.WriteInt32(500);          // Request Time In Milliseconds

        return buffer;
    }

    public static ChatBuffer BuildWhisper(string targetName, string message)
    {
        ChatBuffer buffer = new ();

        buffer.WriteCommand(ChatProtocol.Command.CHAT_CMD_WHISPER);
        buffer.WriteString(targetName);
        buffer.WriteString(message);

        return buffer;
    }

    public static ChatBuffer BuildFriendAdd(string friendName)
    {
        ChatBuffer buffer = new ();

        buffer.WriteCommand(ChatProtocol.Command.CHAT_CMD_REQUEST_BUDDY_ADD);
        buffer.WriteString(friendName);

        return buffer;
    }

    public static ChatBuffer BuildFriendApprove(string friendName)
    {
        ChatBuffer buffer = new ();

        buffer.WriteCommand(ChatProtocol.Command.CHAT_CMD_REQUEST_BUDDY_APPROVE);
        buffer.WriteString(friendName);

        return buffer;
    }

    public static ChatBuffer BuildFriendRemoveNotify(int friendAccountID)
    {
        ChatBuffer buffer = new ();

        buffer.WriteCommand(ChatProtocol.Command.CHAT_CMD_NOTIFY_BUDDY_REMOVE);
        buffer.WriteInt32(friendAccountID);
        buffer.WriteInt32(0); // ID Of The Notification For The Remover
        buffer.WriteInt32(0); // ID Of The Notification For The Removed Friend

        return buffer;
    }

    public static ChatBuffer BuildJoinChannel(string channelName)
    {
        ChatBuffer buffer = new ();

        buffer.WriteCommand(ChatProtocol.Command.CHAT_CMD_JOIN_CHANNEL);
        buffer.WriteString(channelName);

        return buffer;
    }

    public static ChatBuffer BuildJoinChannelWithPassword(string channelName, string password)
    {
        ChatBuffer buffer = new ();

        buffer.WriteCommand(ChatProtocol.Command.CHAT_CMD_JOIN_CHANNEL_PASSWORD);
        buffer.WriteString(channelName);
        buffer.WriteString(password);

        return buffer;
    }

    public static ChatBuffer BuildSetChannelPassword(int channelID, string password)
    {
        ChatBuffer buffer = new ();

        buffer.WriteCommand(ChatProtocol.Command.CHAT_CMD_CHANNEL_SET_PASSWORD);
        buffer.WriteInt32(channelID);
        buffer.WriteString(password);

        return buffer;
    }

    public static ChatBuffer BuildChannelMessage(string message, int channelID)
    {
        ChatBuffer buffer = new ();

        buffer.WriteCommand(ChatProtocol.Command.CHAT_CMD_CHANNEL_MSG);
        buffer.WriteString(message);
        buffer.WriteInt32(channelID);

        return buffer;
    }

    public static ChatBuffer BuildJoinedGame(string gameName, int matchID, bool joinMatchChannel)
    {
        ChatBuffer buffer = new ();

        buffer.WriteCommand(ChatProtocol.Command.CHAT_CMD_JOINED_GAME);
        buffer.WriteString(gameName);
        buffer.WriteInt32(matchID);
        buffer.WriteInt8(Convert.ToByte(joinMatchChannel));

        return buffer;
    }

    public static ChatBuffer BuildTrackPlayerAction(ChatProtocol.ActionCampaign action)
    {
        ChatBuffer buffer = new ();

        buffer.WriteCommand(ChatProtocol.Command.CHAT_CMD_TRACK_PLAYER_ACTION);
        buffer.WriteInt8((byte) action);

        return buffer;
    }

    public static ChatBuffer BuildJoiningGame(string serverAddress)
    {
        ChatBuffer buffer = new ();

        buffer.WriteCommand(ChatProtocol.Command.CHAT_CMD_JOINING_GAME);
        buffer.WriteString(serverAddress);

        return buffer;
    }

    public static ChatBuffer BuildLeftGame()
    {
        ChatBuffer buffer = new ();

        buffer.WriteCommand(ChatProtocol.Command.CHAT_CMD_LEFT_GAME);

        return buffer;
    }

    public static ChatBuffer BuildGroupCreate(ChatProtocol.TMMType groupType, ChatProtocol.TMMGameType gameType = ChatProtocol.TMMGameType.TMM_GAME_TYPE_CAMPAIGN_NORMAL, string mapName = "caldavar")
    {
        ChatBuffer buffer = new ();

        buffer.WriteCommand(ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_CREATE);
        buffer.WriteString(ClientVersion);    // Client Version
        buffer.WriteInt8((byte) groupType);   // Group Type
        buffer.WriteInt8((byte) gameType);    // Game Type
        buffer.WriteString(mapName);          // Map Name
        buffer.WriteString("ap");             // Game Modes
        buffer.WriteString("USE");            // Game Regions
        buffer.WriteBool(true);               // Ranked
        buffer.WriteInt8(0);                  // Match Fidelity
        buffer.WriteInt8(1);                  // Bot Difficulty
        buffer.WriteBool(false);              // Randomise Bots

        return buffer;
    }

    public static ChatBuffer BuildGroupTypeChange(ChatProtocol.TMMType groupType)
    {
        ChatBuffer buffer = new ();

        buffer.WriteCommand(ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_CHANGE_GROUP_TYPE);
        buffer.WriteInt8((byte) groupType);

        return buffer;
    }

    public static ChatBuffer BuildGameOptionUpdate()
    {
        ChatBuffer buffer = new ();

        buffer.WriteCommand(ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GAME_OPTION_UPDATE);
        buffer.WriteInt8((byte) ChatProtocol.TMMGameType.TMM_GAME_TYPE_CAMPAIGN_NORMAL); // Game Type
        buffer.WriteString("caldavar");                                                  // Map Name
        buffer.WriteString("ap");                                                        // Game Modes
        buffer.WriteString("USE");                                                       // Game Regions
        buffer.WriteBool(true);                                                          // Ranked
        buffer.WriteInt8(0);                                                             // Match Fidelity
        buffer.WriteInt8(1);                                                             // Bot Difficulty
        buffer.WriteBool(false);                                                         // Randomise Bots

        return buffer;
    }

    public static ChatBuffer BuildSeasonStatisticsRequest()
    {
        ChatBuffer buffer = new ();

        buffer.WriteCommand(ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_CAMPAIGN_STATS);

        return buffer;
    }

    public static ChatBuffer BuildGroupJoin(string inviteIssuerName)
    {
        ChatBuffer buffer = new ();

        buffer.WriteCommand(ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_JOIN);
        buffer.WriteString(ClientVersion);    // Client Version
        buffer.WriteString(inviteIssuerName); // Invite Issuer Name

        return buffer;
    }

    public static ChatBuffer BuildGroupLeave()
    {
        ChatBuffer buffer = new ();

        buffer.WriteCommand(ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_LEAVE);

        return buffer;
    }

    public static ChatBuffer BuildGroupInvite(string inviteReceiverName)
    {
        ChatBuffer buffer = new ();

        buffer.WriteCommand(ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_INVITE);
        buffer.WriteString(inviteReceiverName); // Invite Receiver Name

        return buffer;
    }

    public static ChatBuffer BuildGroupRejectInvite(string inviterName)
    {
        ChatBuffer buffer = new ();

        buffer.WriteCommand(ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_REJECT_INVITE);
        buffer.WriteString(inviterName); // Inviter Name

        return buffer;
    }

    public static ChatBuffer BuildGroupKick(byte teamSlot)
    {
        ChatBuffer buffer = new ();

        buffer.WriteCommand(ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_KICK);
        buffer.WriteInt8(teamSlot); // Team Slot

        return buffer;
    }

    public static ChatBuffer BuildClanCreate(string clanName, string clanTag, string[] memberNames)
    {
        ChatBuffer buffer = new ();

        buffer.WriteCommand(ChatProtocol.Command.CHAT_CMD_CLAN_CREATE_REQUEST);
        buffer.WriteString(clanName); // Clan Name
        buffer.WriteString(clanTag);  // Clan Tag

        foreach (string memberName in memberNames)
            buffer.WriteString(memberName); // Founding Member Name

        return buffer;
    }

    public static ChatBuffer BuildClanInvite(string inviteReceiverName)
    {
        ChatBuffer buffer = new ();

        buffer.WriteCommand(ChatProtocol.Command.CHAT_CMD_CLAN_ADD_MEMBER);
        buffer.WriteString(inviteReceiverName); // Invite Receiver Name

        return buffer;
    }

    public static ChatBuffer BuildClanInviteAccepted()
    {
        ChatBuffer buffer = new ();

        buffer.WriteCommand(ChatProtocol.Command.CHAT_CMD_CLAN_ADD_ACCEPTED);

        return buffer;
    }

    public static ChatBuffer BuildClanWhisper(string message)
    {
        ChatBuffer buffer = new ();

        buffer.WriteCommand(ChatProtocol.Command.CHAT_CMD_CLAN_WHISPER);
        buffer.WriteString(message);

        return buffer;
    }

    public static ChatBuffer BuildClanPromoteNotify(int targetAccountID)
    {
        ChatBuffer buffer = new ();

        buffer.WriteCommand(ChatProtocol.Command.CHAT_CMD_CLAN_PROMOTE_NOTIFY);
        buffer.WriteInt32(targetAccountID);

        return buffer;
    }

    public static ChatBuffer BuildClanDemoteNotify(int targetAccountID)
    {
        ChatBuffer buffer = new ();

        buffer.WriteCommand(ChatProtocol.Command.CHAT_CMD_CLAN_DEMOTE_NOTIFY);
        buffer.WriteInt32(targetAccountID);

        return buffer;
    }

    public static ChatBuffer BuildClanRemoveNotify(int targetAccountID)
    {
        ChatBuffer buffer = new ();

        buffer.WriteCommand(ChatProtocol.Command.CHAT_CMD_CLAN_REMOVE_NOTIFY);
        buffer.WriteInt32(targetAccountID);

        return buffer;
    }

    public static ChatBuffer BuildGroupJoinQueue()
    {
        ChatBuffer buffer = new ();

        buffer.WriteCommand(ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_JOIN_QUEUE);

        return buffer;
    }

    public static ChatBuffer BuildGroupLeaveQueue()
    {
        ChatBuffer buffer = new ();

        buffer.WriteCommand(ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_LEAVE_QUEUE);

        return buffer;
    }

    public static ChatBuffer BuildGroupPlayerReadyStatus(ChatProtocol.TMMGameType gameType)
    {
        ChatBuffer buffer = new ();

        buffer.WriteCommand(ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_PLAYER_READY_STATUS);
        buffer.WriteInt8(1);               // Ready Status
        buffer.WriteInt8((byte) gameType); // Game Type

        return buffer;
    }

    public static ChatBuffer BuildGroupPlayerLoadingStatus(byte loadingPercent)
    {
        ChatBuffer buffer = new ();

        buffer.WriteCommand(ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_PLAYER_LOADING_STATUS);
        buffer.WriteInt8(loadingPercent);

        return buffer;
    }

    private static async Task<byte[]> ReadExactly(NetworkStream stream, int count, CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[count];
        int offset = 0;

        while (offset < count)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(offset, count - offset), cancellationToken);

            if (read is 0)
                throw new InvalidOperationException("The Connection Closed Before The Expected Bytes Arrived");

            offset += read;
        }

        return buffer;
    }
}
