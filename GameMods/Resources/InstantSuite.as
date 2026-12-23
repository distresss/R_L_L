// RocketSwap InstantSuite.as
// Copyright (C) RocketSwap contributors
// Copyright (C) 2026 distresss (RL Launcher file header only)
// Included unmodified from RocketSwap (https://github.com/RocketSwapDev/RocketSwap),
// apart from this header. Licensed under the GNU General Public License v3.0.
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the
// GNU General Public License for more details.
// You should have received a copy of the GNU General Public License
// along with this program. If not, see <https://www.gnu.org/licenses/>.

package rocketswap.instant {
    import flash.events.TimerEvent;
    import flash.utils.Timer;
    import flash.utils.getTimer;
    import flash.utils.getDefinitionByName;

    public final class InstantSuite {
        private static var timer:Timer;
        private static var config:Object;
        private static var armed:Boolean = false;
        private static var handled:Boolean = false;
        private static var ggSent:Boolean = false;
        private static var pending:Object = null;
        private static var lastState:String = "";
        private static var nextRefresh:int = 0;
        private static var liveRequired:Boolean = false;
        private static var freshAt:int = -1;
        private static var lastReply:String = "";
        private static var activeServer:String = "";
        private static var activePlaylist:int = -1;
        private static var nextPlaylistRead:int = 0;
        private static const MAPS:Array = ["Stadium_P","EuroStadium_P","CS_P","Park_P","TrainStation_P"];

        public static function start(wire:String):void {
            try {
                if (timer != null) return;
                var parts:Array = wire.split("|");
                if (parts.length < 7) return;
                var autoGG:Boolean = parts.length >= 8 && parts[7] == "1";
                if (parts[0] != "1" && !autoGG) return;
                config = {enabled:parts[0]=="1", queue:parts[1]=="1", action:parts[2], delay:Number(parts[3]),
                          map:parts[4], casual:parts[5]=="1", privateMatches:parts[6]=="1", autoGG:autoGG};
                timer = new Timer(200);
                timer.addEventListener(TimerEvent.TIMER,tick);
                timer.start();
                log("started-v6");
            } catch(error:Error) {log("start-failed: "+error.message);}
        }
        private static function api(name:String):Object {
            return getDefinitionByName("tagame.api::"+name);
        }
        private static function log(message:String):void {
            try { api("DevUtil")["Log"]("RocketSwapInstant",message); } catch(ignored:Error) {}
        }
        private static function eligible(event:Object, local:Object):Boolean {
            var kind:String=String(event.MatchType).toUpperCase();
            if (!event.bOnline || !local.bPrimaryPlayer || local.bIsPlayerTrading) return false;
            if (local.bIsInParty && !local.bPartyLeader) return false;
            if (kind=="ONLINE") return Boolean(event.bRankedMatch) || Boolean(config.casual);
            // Tournaments always retain the game's own bracket/return flow.
            return kind=="PRIVATE" && Boolean(config.privateMatches);
        }
        private static function playlistNumber(value:Object):int {
            var number:Number=Number(value);
            return !isNaN(number) && number>0 && number==int(number) ? int(number) : -1;
        }
        private static function playlistKey(value:Object):String {
            return value==null ? "" : String(value).toUpperCase().replace(/[^A-Z0-9]/g,"");
        }
        private static function resolvePlaylist(event:Object):int {
            var direct:int=playlistNumber(event.PlaylistId);
            if(direct>0)return direct;
            // PlaylistId is not always a numeric ID in the UI data store.
            // Resolve the actual match's key/name through the native playlist
            // table before considering the uniquely selected matching mode.
            try {
                var rows:Array=api("Playlists")["getAllRows"]();
                var key:String=playlistKey(event.PlaylistId);
                var name:String=playlistKey(event.PlaylistName);
                var selected:int=-1;
                var count:int=0;
                for(var i:int=0;i<rows.length;i++) {
                    var row:Object=rows[i];
                    var id:int=playlistNumber(row.Id);
                    if(id<1 || row.bTournament || Boolean(row.bRanked)!=Boolean(event.bRankedMatch))continue;
                    if((key.length>0 && (key==playlistKey(row.KeyName) || key==playlistKey(row.Id))) ||
                       (name.length>0 && name==playlistKey(row.FriendlyName)))return id;
                    if(row.bSelected) {selected=id;count++;}
                }
                if(count==1)return selected;
            } catch(ignored:Error) {}
            // -1 is the game's native "search the previous selection" value,
            // used by its own requeue UI. Do not silently drop the request.
            return -1;
        }
        private static function requestQueue(playlist:int, local:Object):void {
            if(!config.queue || local.bIsPlayerTrading ||
               (local.bIsInParty && !local.bPartyLeader) || api("OnlineMatchStatus").bSearching)return;
            log(playlist>0 ? "queue-requested: playlist="+playlist : "queue-requested: previous-selection");
            log(api("Matchmaking")["StartMatchmaking"](playlist) ? "queue-started" : "queue-rejected");
        }
        private static function refresh():void {
            var now:int=getTimer();
            if(now<nextRefresh)return;
            nextRefresh=now+500;
            try {
                var hooks:Object=getDefinitionByName("projectx.proxy::UIShellHooks");
                if(String(hooks["SHELL_CallUnrealFunction"]("GFxShell_TA","Shell",0,"GetResponseString"))!="RocketSwap.DeveloperTitles.v2")return;
                var shell:Object=api("Shell");
                // Passively read the shared bridge poll response (piggybacked on
                // DeveloperTitle's :watch stream) without issuing a competing
                // :send:RSINSTANT request that would clobber live appearance updates.
                shell["CopyToClipboard"]("RocketSwap.DeveloperTitles.v2:poll");
                var reply:String=String(shell["PasteFromClipboard"]());
                var line:String="";
                if(reply.indexOf("RSINS1\t")==0) {
                    line=reply.substr(7).split("\n")[0];
                } else if(reply.indexOf("RSINS1\n")==0) {
                    line=reply.substr(7).split("\n")[0];
                }
                if(line.length>0 && line!=lastReply) {
                    lastReply=line;freshAt=now;
                    var parts:Array=line.split("|");
                    if(parts.length>=7) {
                        config.enabled=parts[0]=="1";config.queue=parts[1]=="1";
                        config.action=parts[2];config.delay=Number(parts[3]);
                        config.casual=parts[5]=="1";config.privateMatches=parts[6]=="1";
                        config.autoGG=parts.length>=8 && parts[7]=="1";
                    }
                }
            } catch(ignored:Error) {}
        }
        private static function sendGG():void {
            try {
                var chat:Object = api("Chat");
                if (chat != null && chat["SendChatMessage"] != null) {
                    chat["SendChatMessage"]("gg", false);
                    log("auto-gg-sent-api");
                    return;
                }
            } catch (ignored:Error) {}
            try {
                var hooks:Object = getDefinitionByName("projectx.proxy::UIShellHooks");
                hooks["SHELL_CallUnrealFunction"]("GFxData_Chat_TA", "Chat", 0, "SendChatMessage", "gg", false);
                log("auto-gg-sent-hook");
                return;
            } catch (ignored2:Error) {}
            try {
                var hooks2:Object = getDefinitionByName("projectx.proxy::UIShellHooks");
                hooks2["SHELL_CallUnrealFunction"]("GFxData_Chat_TA", "Chat", 0, "SendGlobalChatMessage", "gg", false);
                log("auto-gg-sent-global");
            } catch (error:Error) {
                log("auto-gg-failed: " + error.message);
            }
        }
        private static function tick(tickEvent:TimerEvent):void {
            try {
                refresh();
                if(liveRequired && (freshAt<0 || getTimer()-freshAt>1500))return;
                if(!config.enabled && !config.autoGG) {armed=false;pending=null;handled=true;ggSent=false;return;}
                var event:Object=api("GameEvent");
                var local:Object=api("LocalPlayer");
                var state:String=String(event.GameState).toUpperCase();
                var observed:String="state="+state+" kind="+String(event.MatchType)+
                    " online="+String(event.bOnline)+" ranked="+String(event.bRankedMatch)+
                    " primary="+String(local.bPrimaryPlayer)+" leader="+String(local.bPartyLeader)+
                    " penalty="+String(event.bHasLeaveMatchPenalty);
                if(observed!=lastState) {lastState=observed;log(observed);}
                if (event.bServerTraveling) {
                    activeServer="";activePlaylist=-1;nextPlaylistRead=0;
                    armed=false;handled=false;ggSent=false;pending=null;return;
                }
                if ((state=="ACTIVE" || state=="COUNTDOWN") && !event.bFullMatchWinnerDecided) {
                    if(activeServer!=String(event.ServerName)) {
                        activeServer=String(event.ServerName);activePlaylist=-1;nextPlaylistRead=0;
                    }
                    if(activePlaylist<0 && getTimer()>=nextPlaylistRead) {
                        nextPlaylistRead=getTimer()+1000;
                        var found:int=resolvePlaylist(event);
                        if(found>0)activePlaylist=found;
                    }
                    armed=true;handled=false;ggSent=false;pending=null;return;
                }
                var finished:Boolean=Boolean(event.bFullMatchWinnerDecided) || state=="FINISHED" || state=="POSTGAME";
                if (!finished) return;
                if (config.autoGG && armed && !ggSent && Boolean(local.bPrimaryPlayer)) {
                    ggSent=true;
                    sendGG();
                }
                if (!config.enabled || !eligible(event,local)) return;
                if (!armed || handled) return;
                var now:int=getTimer();
                if (pending==null) {
                    pending={due:now+config.delay*1000, server:String(event.ServerName),
                             playlist:activePlaylist>0 ? activePlaylist : resolvePlaylist(event),
                             kind:String(event.MatchType)};
                    log("match-ended; waiting");
                }
                if (pending.server!=String(event.ServerName)) {
                    pending=null;armed=false;return;
                }
                // Never leave a match while the game's penalty flag is active.
                if (now<pending.due || event.bHasLeaveMatchPenalty) {
                    if(now>pending.due+15000) {handled=true;pending=null;log("cancelled: end state did not become safe");}
                    return;
                }
                var action:Object=pending;
                handled=true;armed=false;pending=null; // set before any synchronous native callback
                if (event.bServerTraveling) return;
                if (config.action=="freeplay") {
                    api("Training")["PlayFreeplayWithoutPopup"]();
                    log("freeplay-requested");
                } else if (config.action=="menu") {
                    api("Shell")["ExitToMainMenu"]();log("menu-requested");
                }
                // Native travel is requested synchronously and completes on a
                // later frame. Submit matchmaking after that request using the
                // captured online match, before this UI movie is unloaded.
                if(String(action.kind).toUpperCase()=="ONLINE")requestQueue(int(action.playlist),local);
            } catch(error:Error) {
                pending=null;armed=false;handled=true;
                log("stopped: "+error.message);
            }
        }
    }
}
