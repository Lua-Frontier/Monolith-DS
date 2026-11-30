// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Goobstation.Shared.MartialArts;
using Content.Server.Chat.Systems;
using Content.Shared.Chat;

namespace Content.Goobstation.Server.MartialArts;

public sealed partial class MartialArtsSystem : SharedMartialArtsSystem // LuaM
{
    [Dependency] private ChatSystem _chat = default!; // LuaM

    protected override void Say(EntityUid uid, LocId saying)
    {
        _chat.TrySendInGameICMessage(uid, Loc.GetString(saying), InGameICChatType.Speak, false);
    }
}
