using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;
using CsTimer = CounterStrikeSharp.API.Modules.Timers.Timer;

namespace ConsoleChatManager;

public enum MessageType { Static, Countdown }

public class ParseResult
{
    public bool IsValid { get; set; }
    public MessageType Type { get; set; }
    public int Seconds { get; set; }
    public string Prefix { get; set; } = "";
    public string Suffix { get; set; } = "";
    public bool IsMmss { get; set; }
    public string Unit { get; set; } = "";
}

public class MessageParser
{
    private static readonly Regex[] CompiledRegexes = {
        new(@"\d+\s*[vVxX/]\s*\d+", RegexOptions.Compiled),
        new(@"(?<!\d)(\d{1,3}):([0-5]?\d)(?!\d)", RegexOptions.Compiled),
        new(@"(?<![A-Za-z0-9])(\d{1,4})\s*(s|sec|secs|second|seconds|초|m|min|mins|minute|minutes|분)\b", 
            RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"^\s*(\d{1,4})\s*[.!?]?\s*$", RegexOptions.Compiled),
        new(@"\b(\d{1,4})\b", RegexOptions.Compiled)
    };

    // 시스템 메시지 필터 패턴들
    private static readonly Regex[] SystemMessageFilters = {
        new(@"^stripper\s+update\s+\d{2}\.\d{2}\.\d{2}$", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"^stripper\s+update\s+\d{2}/\d{2}/\d{2}$", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"^stripper\s+update\s+\d{4}-\d{2}-\d{2}$", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"^stripper\s+update", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"^strippercs2", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"^CONSOLE:", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"^\[.*\]\s*stripper", RegexOptions.IgnoreCase | RegexOptions.Compiled)
    };

    private const int MaxCountdownSeconds = 61;

    public static ParseResult TryParseMessage(string message)
    {
        var result = new ParseResult { IsValid = false };
        
        if (string.IsNullOrWhiteSpace(message))
            return result;

        // 시스템 메시지 필터링
        if (IsSystemMessage(message))
            return result;

        try
        {
            // Skip ratio patterns (e.g., "5v5", "10/20")
            if (CompiledRegexes[0].IsMatch(message))
                return result;
            
            // MM:SS format
            var m1 = CompiledRegexes[1].Match(message);
            if (m1.Success)
            {
                var m = int.Parse(m1.Groups[1].Value);
                var s = int.Parse(m1.Groups[2].Value);
                var total = m * 60 + s;
                if (total > 0 && total <= MaxCountdownSeconds)
                {
                    result.IsValid = true;
                    result.Type = MessageType.Countdown;
                    result.Seconds = total;
                    result.Prefix = message[..m1.Index];
                    result.Suffix = message[(m1.Index + m1.Length)..];
                    result.IsMmss = true;
                    return result;
                }
            }
            
            // Number with unit
            var m2 = CompiledRegexes[2].Match(message);
            if (m2.Success)
            {
                var v = int.Parse(m2.Groups[1].Value);
                var unit = m2.Groups[2].Value ?? "";
                var total = unit.StartsWith("m", StringComparison.OrdinalIgnoreCase) || unit == "분" ? v * 60 : v;
                if (total > 0 && total <= MaxCountdownSeconds)
                {
                    result.IsValid = true;
                    result.Type = MessageType.Countdown;
                    result.Seconds = total;
                    result.Prefix = message[..m2.Index];
                    result.Suffix = message[(m2.Index + m2.Length)..];
                    result.IsMmss = false;
                    result.Unit = unit;
                    return result;
                }
            }
            
            // Simple number at start/end
            var m3 = CompiledRegexes[3].Match(message);
            if (m3.Success)
            {
                var total = int.Parse(m3.Groups[1].Value);
                if (total > 0 && total <= MaxCountdownSeconds)
                {
                    result.IsValid = true;
                    result.Type = MessageType.Countdown;
                    result.Seconds = total;
                    result.Prefix = "";
                    result.Suffix = "";
                    result.IsMmss = false;
                    return result;
                }
            }

            // Any number in message
            var m4 = CompiledRegexes[4].Match(message);
            if (m4.Success)
            {
                var total = int.Parse(m4.Groups[1].Value);
                if (total > 0 && total <= MaxCountdownSeconds)
                {
                    result.IsValid = true;
                    result.Type = MessageType.Countdown;
                    result.Seconds = total;
                    result.Prefix = message[..m4.Index];
                    result.Suffix = message[(m4.Index + m4.Length)..];
                    result.IsMmss = false;
                    return result;
                }
            }
        }
        catch (Exception)
        {
            // Return invalid result on any parsing error
            return result;
        }
        
        return result;
    }

    private static bool IsSystemMessage(string message)
    {
        foreach (var filter in SystemMessageFilters)
        {
            if (filter.IsMatch(message))
                return true;
        }
        return false;
    }
}

public class ActiveHudMessage
{
    public MessageType Type { get; init; }
    public DateTimeOffset ExpiryTime { get; init; }
    public string? StaticText { get; init; }
    public string? TplPrefix { get; init; }
    public string? TplSuffix { get; init; }
    public bool TplIsMmss { get; init; }
    public string? TplUnit { get; init; }

    public string GetCurrentText()
    {
        if (Type == MessageType.Static)
        {
            return StaticText ?? "";
        }
        var remaining = ExpiryTime - DateTimeOffset.UtcNow;
        var secs = (int)Math.Ceiling(remaining.TotalSeconds);
        if (secs < 0) secs = 0;

        if (TplIsMmss)
            return $"{TplPrefix}{FormatMMSS(secs)}{TplSuffix}";

        var unit = AdjustUnit(TplUnit ?? "", secs);
        var mid  = string.IsNullOrEmpty(unit) ? $"{secs}" : $"{secs} {unit}";
        return $"{TplPrefix}{mid}{TplSuffix}";
    }
    
    private static string FormatMMSS(int t)
    {
        if (t < 0) t = 0;
        var m = t / 60; var s = t % 60;
        return $"{m:00}:{s:00}";
    }
    
    private static string AdjustUnit(string unit, int n)
    {
        var u = unit.ToLowerInvariant();
        if (u is "초" or "분") return unit;
        return u switch {
            "second" or "seconds" => n == 1 ? "second" : "seconds",
            "sec" or "secs"       => n == 1 ? "sec"    : "secs",
            "s"                   => "s",
            "minute" or "minutes" => n == 1 ? "minute" : "minutes",
            "min" or "mins"       => n == 1 ? "min"    : "mins",
            "m"                   => "m",
            _ => unit
        };
    }
}

[MinimumApiVersion(80)]
public class ConsoleChatManagerPlugin : BasePlugin
{
    public override string ModuleName => "Console Chat Manager";
    public override string ModuleVersion => "1.0.0";
    public override string ModuleAuthor => "Tsukasa";
    public override string ModuleDescription => "Manages console 'say' commands and displays them as HUD alerts.";

    private const bool KeepOriginalConsoleSay = true;
    private const int  DefaultMessageDuration  = 3;
    private readonly ConcurrentQueue<ActiveHudMessage> _activeMessages = new();
    private CsTimer? _displayManagerTimer;
    private readonly object _lockObject = new();
    
    private string? _lastAddedMessage;
    private DateTimeOffset _lastAddedAt = DateTimeOffset.MinValue;
    private ActiveHudMessage? _currentCountdown;

    public override void Load(bool hotReload)
    {
        RegisterListener<Listeners.OnMapEnd>(OnMapEnd);
        RegisterListener<Listeners.OnMapStart>(OnMapStart);
        RegisterEventHandler<EventRoundStart>(OnRoundStart);
        RegisterEventHandler<EventRoundEnd>(OnRoundEnd);
        AddCommandListener("say", OnSayPre, HookMode.Pre);
        StartDisplayTimer();
    }

    public override void Unload(bool hotReload)
    {
        ShutdownSystem();
        base.Unload(hotReload);
    }
    
    private void OnMapEnd()
    {
        ShutdownSystem();
    }

    private void OnMapStart(string mapName)
    {
        // 새 맵이 시작될 때 타이머를 다시 시작
        StartDisplayTimer();
    }

    private HookResult OnRoundStart(EventRoundStart @event, GameEventInfo info)
    {
        // 라운드 시작 시 카운트다운 상태 초기화
        ResetCountdownState();
        return HookResult.Continue;
    }

    private HookResult OnRoundEnd(EventRoundEnd @event, GameEventInfo info)
    {
        // 라운드 종료 시 카운트다운 상태 초기화
        ResetCountdownState();
        return HookResult.Continue;
    }

    private void StartDisplayTimer()
    {
        try
        {
            // 기존 타이머가 있다면 정리
            _displayManagerTimer?.Kill();
            _displayManagerTimer = null;
            
            // 새 타이머 시작
            _displayManagerTimer = AddTimer(0.1f, UpdateHudDisplay, TimerFlags.REPEAT | TimerFlags.STOP_ON_MAPCHANGE);
        }
        catch (Exception)
        {
            // 타이머 시작 실패 시 무시
        }
    }

    private void ResetCountdownState()
    {
        lock (_lockObject)
        {
            _currentCountdown = null;
            _lastAddedMessage = null;
            _lastAddedAt = DateTimeOffset.MinValue;
        }
    }

    private void ShutdownSystem()
    {
        try
        {
            _displayManagerTimer?.Kill();
            _displayManagerTimer = null;
            
            lock (_lockObject)
            {
                while (_activeMessages.TryDequeue(out _)) { }
                _currentCountdown = null;
                _lastAddedMessage = null;
                _lastAddedAt = DateTimeOffset.MinValue;
            }
        }
        catch (Exception)
        {
            // Ignore cleanup errors
        }
    }

    private HookResult OnSayPre(CCSPlayerController? who, CommandInfo cmd)
    {
        try
        {
            if (who != null && who.IsValid) return HookResult.Continue;
            
            var raw = cmd.ArgString?.Trim().Trim('"') ?? "";
            if (string.IsNullOrEmpty(raw)) return HookResult.Continue;
            
            var now = DateTimeOffset.UtcNow;
            if (raw == _lastAddedMessage && (now - _lastAddedAt).TotalSeconds < 1.0)
                return KeepOriginalConsoleSay ? HookResult.Continue : HookResult.Handled;
            
            _lastAddedMessage = raw; 
            _lastAddedAt = now;

            var parseResult = MessageParser.TryParseMessage(raw);
            if (parseResult.IsValid)
            {
                // 카운트다운 메시지 처리
                HandleCountdownMessage(parseResult, now);
            }
            else
            {
                // 정적 메시지 처리
                _activeMessages.Enqueue(new ActiveHudMessage
                {
                    Type = MessageType.Static,
                    ExpiryTime = now.AddSeconds(DefaultMessageDuration),
                    StaticText = raw
                });
            }

            return KeepOriginalConsoleSay ? HookResult.Continue : HookResult.Handled;
        }
        catch (Exception)
        {
            return HookResult.Continue;
        }
    }

    private void HandleCountdownMessage(ParseResult parseResult, DateTimeOffset now)
    {
        lock (_lockObject)
        {
            // 기존 카운트다운이 있고, 새로운 카운트다운이 더 짧은 시간이면 업데이트
            if (_currentCountdown != null && 
                _currentCountdown.Type == MessageType.Countdown &&
                parseResult.Seconds < _currentCountdown.ExpiryTime.Subtract(now).TotalSeconds)
            {
                // 기존 카운트다운을 새 것으로 교체 (연속 카운트다운 처리)
                _currentCountdown = new ActiveHudMessage
                {
                    Type = MessageType.Countdown,
                    ExpiryTime = now.AddSeconds(parseResult.Seconds),
                    TplPrefix = parseResult.Prefix,
                    TplSuffix = parseResult.Suffix,
                    TplIsMmss = parseResult.IsMmss,
                    TplUnit = parseResult.Unit
                };
            }
            else if (_currentCountdown == null || 
                     _currentCountdown.Type != MessageType.Countdown ||
                     now >= _currentCountdown.ExpiryTime)
            {
                // 새로운 카운트다운 시작
                _currentCountdown = new ActiveHudMessage
                {
                    Type = MessageType.Countdown,
                    ExpiryTime = now.AddSeconds(parseResult.Seconds),
                    TplPrefix = parseResult.Prefix,
                    TplSuffix = parseResult.Suffix,
                    TplIsMmss = parseResult.IsMmss,
                    TplUnit = parseResult.Unit
                };
            }
            // 만약 새로운 카운트다운이 기존 것보다 더 긴 시간이면 무시 (중복 방지)
        }
    }

    private void UpdateHudDisplay()
    {
        try
        {
            var now = DateTimeOffset.UtcNow;
            var validMessages = new List<ActiveHudMessage>();
            
            // Clean up expired messages and collect valid ones
            lock (_lockObject)
            {
                while (_activeMessages.TryDequeue(out var message))
                {
                    if (now < message.ExpiryTime)
                    {
                        validMessages.Add(message);
                    }
                }
                
                // Re-queue valid messages
                foreach (var message in validMessages)
                {
                    _activeMessages.Enqueue(message);
                }

                // 현재 카운트다운이 유효하면 추가
                if (_currentCountdown != null && 
                    _currentCountdown.Type == MessageType.Countdown &&
                    now < _currentCountdown.ExpiryTime)
                {
                    validMessages.Add(_currentCountdown);
                }
                else if (_currentCountdown != null && now >= _currentCountdown.ExpiryTime)
                {
                    // 만료된 카운트다운 정리
                    _currentCountdown = null;
                }
            }

            if (validMessages.Count == 0) return;

            var messageTexts = new List<string>();
            foreach (var msg in validMessages)
            {
                try
                {
                    messageTexts.Add(msg.GetCurrentText());
                }
                catch (Exception)
                {
                    // Skip problematic messages
                    continue;
                }
            }
            
            if (messageTexts.Count == 0) return;
            
            var combinedString = string.Join("\n", messageTexts);

            var validPlayers = Utilities.GetPlayers()
                .Where(p => p is { IsValid: true, IsBot: false, IsHLTV: false })
                .ToList();

            foreach (var player in validPlayers)
            {
                try
                {
                    player.PrintToCenterAlert(combinedString);
                }
                catch (Exception)
                {
                    // Skip problematic players
                    continue;
                }
            }
        }
        catch (Exception)
        {
            // Ignore update errors to prevent timer crashes
        }
    }

}