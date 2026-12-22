using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using R3;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Utilities;

namespace Rubickanov.Input
{
    /// <summary>
    /// One key the player may choose: a binding of a rebindable action under one scheme, a composite's part on its own
    /// (Move's up). <see cref="Id"/> names it in the saved keys and a console: jump, move.up, jump.pad; a second binding
    /// of one scheme gets .2.
    /// </summary>
    public sealed class RebindSlot
    {
        public RebindSlot(string id, InputAction action, int bindingIndex, ControlScheme scheme, string? part)
        {
            Id = id;
            Action = action;
            BindingIndex = bindingIndex;
            Scheme = scheme;
            Part = part;
        }

        public string Id { get; }
        public InputAction Action { get; }
        public int BindingIndex { get; }
        public ControlScheme Scheme { get; }

        /// <summary>The composite part ("up"); null for a plain binding.</summary>
        public string? Part { get; }

        public InputBinding Binding => Action.bindings[BindingIndex];

        public override string ToString() => Id;
    }

    public enum RebindKind
    {
        /// <summary>The key was free: the slot has it now.</summary>
        Bound,

        /// <summary>
        /// Another slot has the key (<see cref="RebindResult.Other"/>) and the two keys can trade places; nothing changed.
        /// The player is asked, and a yes is <see cref="ControlBindings.Swap"/>.
        /// </summary>
        Taken,

        /// <summary>The slot already has the key.</summary>
        Unchanged,

        /// <summary>
        /// Not a key this slot takes: another scheme's device, the cancel keys, the OS keys, the mouse's movement. With
        /// <see cref="RebindResult.Other"/>: that slot would have to trade keys with it and cannot take the other key.
        /// </summary>
        Refused,

        /// <summary>The player backed out (Esc, Start) or the listening was called off.</summary>
        Cancelled,
    }

    /// <summary>What came of choosing <see cref="Path"/> for <see cref="Slot"/>.</summary>
    public readonly struct RebindResult
    {
        public readonly RebindKind Kind;
        public readonly RebindSlot Slot;

        /// <summary>The key chosen, a binding path ("&lt;Keyboard&gt;/f"); null when cancelled.</summary>
        public readonly string? Path;

        /// <summary>Taken: the slot that has the key. Bound by a swap: the slot that took this slot's old key.</summary>
        public readonly RebindSlot? Other;

        private readonly IReadOnlyList<RebindSlot>? _others;

        public RebindResult(RebindKind kind, RebindSlot slot, string? path, RebindSlot? other = null,
            IReadOnlyList<RebindSlot>? others = null)
        {
            Kind = kind;
            Slot = slot;
            Path = path;
            Other = other;
            _others = others;
        }

        /// <summary>
        /// Taken: every other slot whose key a swap changes, <see cref="Other"/> among them. Bound by a swap: every other
        /// slot whose key it changed. Empty otherwise.
        /// </summary>
        public IReadOnlyList<RebindSlot> Others => _others ?? Array.Empty<RebindSlot>();

        public override string ToString() => Other != null ? $"{Kind} {Slot} {Path} ({Other})" : $"{Kind} {Slot} {Path}";
    }

    /// <summary>
    /// The player's own keys for the actions <see cref="RebindOptions"/> names; every other binding stays fixed. A key
    /// another slot of the same scheme has comes back <see cref="RebindKind.Taken"/> and changes nothing until the player
    /// agrees to swap (<see cref="Swap"/>). No rebind, swap or load leaves two slots that clash on one key. The keys go out and come back as JSON (<see cref="ToJson"/>,
    /// <see cref="LoadJson"/>), only those that differ from the defaults, by slot id; <see cref="Changed"/> says when to
    /// keep them. One per input.
    /// </summary>
    public sealed class ControlBindings : IDisposable
    {
        private readonly IInputActionCollection2 _input;
        private readonly InputBlocker _blocker;
        private readonly RebindOptions _options;
        private readonly List<RebindSlot> _slots;
        private readonly Dictionary<RebindSlot, List<FollowerBinding>> _followers;
        private readonly Subject<Unit> _changed = new();
        private readonly CancellationTokenSource _life = new();

        /// <param name="blocker">Takes every map away while a key is listened for: Unity rebinds only disabled actions.</param>
        public ControlBindings(IInputActionCollection2 input, InputBlocker blocker, RebindOptions options)
        {
            _input = input ?? throw new ArgumentNullException(nameof(input));
            _blocker = blocker ?? throw new ArgumentNullException(nameof(blocker));
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _slots = BuildSlots(input, options);
            _followers = BuildFollowers(input, options, _slots);
            foreach (RebindSlot slot in _slots)
            {
                Sync(slot);
            }
        }

        /// <summary>What the player may rebind, how slots follow and group.</summary>
        public RebindOptions Options => _options;

        /// <summary>Every key the player may choose, keyboard's first.</summary>
        public IReadOnlyList<RebindSlot> Slots => _slots;

        /// <summary>A key is being listened for (<see cref="ListenAsync"/>).</summary>
        public bool IsListening { get; private set; }

        /// <summary>The player's keys changed: a key bound or swapped, slots reset. Keep <see cref="ToJson"/> now.</summary>
        public Observable<Unit> Changed => _changed;

        /// <summary>The slot called <paramref name="id"/>, case aside; null for none.</summary>
        public RebindSlot? Find(string id)
        {
            foreach (RebindSlot slot in _slots)
            {
                if (string.Equals(slot.Id, id, StringComparison.OrdinalIgnoreCase))
                {
                    return slot;
                }
            }

            return null;
        }

        /// <summary>The key <paramref name="slot"/> has now.</summary>
        public string Current(RebindSlot slot) => slot.Binding.effectivePath;

        /// <summary>The key <paramref name="slot"/> has by default.</summary>
        public string Default(RebindSlot slot) => slot.Binding.path;

        public bool IsDefault(RebindSlot slot) => Same(Current(slot), Default(slot));

        /// <summary>
        /// The first other slot of <paramref name="slot"/>'s scheme that has <paramref name="path"/>, not counting actions
        /// <see cref="RebindOptions.Apart(string[])"/> from its own; null for none. A slot's followers count as the slot: the key
        /// clashes if any of the one's actions is read with any of the other's.
        /// </summary>
        public RebindSlot? Holder(RebindSlot slot, string path)
        {
            foreach (RebindSlot other in _slots)
            {
                if (other != slot && other.Scheme == slot.Scheme && Same(Current(other), path) && Clash(slot, other))
                {
                    return other;
                }
            }

            return null;
        }

        /// <summary>Gives <paramref name="slot"/> the key <paramref name="path"/> if it is free, or says why not.</summary>
        public RebindResult Set(RebindSlot slot, string path)
        {
            RebindResult result = Check(slot, path);
            if (result.Kind == RebindKind.Bound)
            {
                Apply(slot, path);
                _changed.OnNext(Unit.Default);
            }

            return result;
        }

        /// <summary>
        /// The player agreed to <paramref name="taken"/>: the two keys trade places, as one change. The slot takes the key
        /// and the slots it clashes with there take its old one; a slot that shared the old key and clashes with one of
        /// those takes the new key in turn, and so on, so nothing clashes after (<see cref="RebindResult.Others"/>). Comes
        /// back Bound with the other slot, Refused if one of the slots cannot take its key, or as <see cref="Set"/> would
        /// if the key has come free or moved on since.
        /// </summary>
        public RebindResult Swap(RebindResult taken)
        {
            RebindSlot slot = taken.Slot;
            RebindSlot? other = taken.Other;
            if (taken.Kind != RebindKind.Taken || other == null || taken.Path == null || !Same(Current(other), taken.Path))
            {
                return taken.Path != null ? Set(slot, taken.Path) : taken;
            }

            RebindResult trade = Trade(slot, taken.Path, other);
            if (trade.Kind != RebindKind.Taken)
            {
                return trade;
            }

            string old = Current(slot);
            foreach (RebindSlot moved in trade.Others)
            {
                Apply(moved, Same(Current(moved), old) ? taken.Path : old);
            }

            Apply(slot, taken.Path);
            _changed.OnNext(Unit.Default);
            return new RebindResult(RebindKind.Bound, slot, taken.Path, other, trade.Others);
        }

        /// <summary>Gives <paramref name="slot"/> its default key back; Taken if another slot has it now.</summary>
        public RebindResult Reset(RebindSlot slot) => Set(slot, Default(slot));

        /// <summary>Every slot back to its default key.</summary>
        public void ResetAll()
        {
            foreach (RebindSlot slot in _slots)
            {
                Clear(slot);
            }

            _changed.OnNext(Unit.Default);
        }

        /// <summary>Every slot of <paramref name="scheme"/> back to its default key; the other scheme's keep theirs.</summary>
        public void ResetAll(ControlScheme scheme)
        {
            foreach (RebindSlot slot in _slots)
            {
                if (slot.Scheme == scheme)
                {
                    Clear(slot);
                }
            }

            _changed.OnNext(Unit.Default);
        }

        /// <summary>
        /// Waits for the player to press the key for <paramref name="slot"/>: a key or mouse button for a keyboard slot, a
        /// pad control for a pad slot. The cancel key or button backs out. Every map is blocked meanwhile, so nothing else
        /// hears the press. A free key is bound; a taken one comes back Taken for the player to agree to the swap. With
        /// the input's <c>devices</c> set (a local player's), only those devices are heard, the cancel key or button too,
        /// and a slot of a scheme the player has no device for comes back Cancelled at once.
        /// </summary>
        public UniTask<RebindResult> ListenAsync(RebindSlot slot, CancellationToken ct)
        {
            if (slot == null)
            {
                throw new ArgumentNullException(nameof(slot));
            }

            if (IsListening)
            {
                throw new InvalidOperationException("A key is already being listened for");
            }

            return ct.IsCancellationRequested || _life.IsCancellationRequested || !HasDeviceFor(slot.Scheme)
                ? UniTask.FromResult(new RebindResult(RebindKind.Cancelled, slot, null))
                : ListenCoreAsync(slot, ct);
        }

        /// <summary>The keys that differ from the defaults as JSON, by slot id: what to keep.</summary>
        public string ToJson()
        {
            var keys = new List<KeyValuePair<string, string>>();
            foreach (RebindSlot slot in _slots)
            {
                if (!IsDefault(slot))
                {
                    keys.Add(new KeyValuePair<string, string>(slot.Id, Current(slot)));
                }
            }

            return BindingsJson.Write(keys);
        }

        /// <summary>
        /// Takes the keys kept as <see cref="ToJson"/> wrote them: every slot the JSON leaves out has its default. Throws
        /// <see cref="FormatException"/>, changing nothing, when <paramref name="json"/> is not that: keep the text aside.
        /// A slot that is gone or a key the slot does not take is dropped with a warning; of two slots that clash on one key
        /// one goes back to its default, and only as many as it takes: the defaults never clash, the other keys stay.
        /// <paramref name="source"/> names where the text came from in the warnings. Not a <see cref="Changed"/>: the keys
        /// are as kept.
        /// </summary>
        public void LoadJson(string json, string source = "controls")
        {
            Dictionary<string, string?> keys = BindingsJson.Read(json);
            var kept = new Dictionary<RebindSlot, string>();
            foreach (KeyValuePair<string, string?> key in keys)
            {
                RebindSlot? slot = Find(key.Key);
                if (slot == null)
                {
                    Debug.LogWarning($"[Input] {source}: no key is called {key.Key}; its {key.Value} is dropped");
                }
                else if (key.Value == null || !Takes(slot, key.Value))
                {
                    Debug.LogWarning($"[Input] {source}: {key.Value ?? "no text"} is not a key {slot.Id} takes; it keeps {Default(slot)}");
                }
                else
                {
                    kept[slot] = key.Value;
                }
            }

            foreach (RebindSlot slot in _slots)
            {
                Apply(slot, kept.TryGetValue(slot, out string? path) ? path : Default(slot));
            }

            ResetClashing(source);
        }

        public void Dispose()
        {
            if (_life.IsCancellationRequested)
            {
                return;
            }

            _life.Cancel();
            _life.Dispose();
            _changed.Dispose();
        }

        private async UniTask<RebindResult> ListenCoreAsync(RebindSlot slot, CancellationToken ct)
        {
            IsListening = true;
            _blocker.Set(this, true, InputScope.All);
            var done = new UniTaskCompletionSource<RebindResult>();
            RebindResult chosen = default;
            InputActionRebindingExtensions.RebindingOperation? operation = null;
            try
            {
                operation = Listen(slot)
                    .OnApplyBinding((_, path) => chosen = Set(slot, path))
                    .OnComplete(_ => done.TrySetResult(chosen))
                    .OnCancel(_ => done.TrySetResult(new RebindResult(RebindKind.Cancelled, slot, null)));
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _life.Token);
                // The operation hooks the input system and swallows what matches it until it is disposed.
                InputActionRebindingExtensions.RebindingOperation started = operation;
                using CancellationTokenRegistration stop = linked.Token.Register(() => started.Cancel());
                operation.Start();
                return await done.Task;
            }
            finally
            {
                operation?.Dispose();
                _blocker.Set(this, false);
                IsListening = false;
            }
        }

        private InputActionRebindingExtensions.RebindingOperation Listen(RebindSlot slot)
        {
            string cancelButton = _options.CancelButton;
            ReadOnlyArray<InputDevice>? devices = _input.devices;
            InputActionRebindingExtensions.RebindingOperation operation =
                (devices == null ? slot.Action.PerformInteractiveRebinding(slot.BindingIndex) : PlayersOperation(slot))
                // A slot is one key whatever its action reads: a d-pad's way, not the d-pad whole nor its axis.
                .WithExpectedControlType("Button")
                .WithMagnitudeHavingToBeGreaterThan(_options.Actuation)
                .OnMatchWaitForAnother(_options.SettleTime)
                .OnPotentialMatch(op =>
                {
                    if (op.candidates.Count > 0 && InputControlPath.Matches(cancelButton, op.candidates[0]))
                    {
                        op.Cancel();
                    }
                });
            if (devices == null)
            {
                // The pad's cancel backs out whatever the slot; it has to be a candidate to be seen.
                operation.WithCancelingThrough(_options.CancelKey).WithControlsHavingToMatchPath(cancelButton);
                if (slot.Scheme == ControlScheme.Pad)
                {
                    operation.WithControlsHavingToMatchPath("<Gamepad>");
                }
                else
                {
                    operation.WithControlsHavingToMatchPath("<Keyboard>");
                    foreach (string button in _options.MouseButtons)
                    {
                        operation.WithControlsHavingToMatchPath(button);
                    }
                }
            }
            else
            {
                HearOnly(operation, slot.Scheme, devices.Value);
            }

            // A pattern over the slot's own default stays out, or the player could not press that key back; Set refuses
            // the others it covers.
            foreach (IReadOnlyList<string> patterns in new[] { ExcludedFor(slot.Scheme), _options.ExcludedFor(NameOf(slot.Action)) })
            {
                foreach (string excluded in patterns)
                {
                    if (!Matches(excluded, Default(slot)))
                    {
                        operation.WithControlsExcluding(excluded);
                    }
                }
            }

            return operation;
        }

        // PerformInteractiveRebinding without a target binding: a target binding in a control scheme lets in every device
        // the scheme names, every pad among them. The slot is applied by Set anyway.
        private static InputActionRebindingExtensions.RebindingOperation PlayersOperation(RebindSlot slot) =>
            new InputActionRebindingExtensions.RebindingOperation()
                .WithAction(slot.Action)
                .WithControlsExcluding("<Pointer>/delta")
                .WithControlsExcluding("<Pointer>/position")
                .WithControlsExcluding("<Touchscreen>/touch*/position")
                .WithControlsExcluding("<Touchscreen>/touch*/delta")
                .WithControlsExcluding("<Mouse>/clickCount")
                .WithMatchingEventsBeingSuppressed();

        private bool HasDeviceFor(ControlScheme scheme)
        {
            ReadOnlyArray<InputDevice>? devices = _input.devices;
            if (devices == null)
            {
                return true;
            }

            foreach (InputDevice device in devices.Value)
            {
                if (scheme == ControlScheme.Pad ? device is Gamepad : device is Keyboard)
                {
                    return true;
                }
            }

            return false;
        }

        // The same paths as for every device, each made the player's own device's: another player's keys are no
        // candidates and their Esc or Start cancels nothing.
        private void HearOnly(InputActionRebindingExtensions.RebindingOperation operation, ControlScheme scheme,
            ReadOnlyArray<InputDevice> devices)
        {
            foreach (InputDevice device in devices)
            {
                switch (device)
                {
                    case Gamepad pad:
                        IncludeOn(operation, pad, _options.CancelButton);
                        if (scheme == ControlScheme.Pad)
                        {
                            operation.WithControlsHavingToMatchPath(pad.path);
                        }

                        break;
                    case Keyboard keyboard:
                        InputControl? cancel = InputControlPath.TryFindControl(keyboard, _options.CancelKey);
                        if (cancel != null)
                        {
                            operation.WithCancelingThrough(cancel);
                        }

                        if (scheme == ControlScheme.Keys)
                        {
                            operation.WithControlsHavingToMatchPath(keyboard.path);
                        }

                        break;
                    case Mouse mouse when scheme == ControlScheme.Keys:
                        foreach (string button in _options.MouseButtons)
                        {
                            IncludeOn(operation, mouse, button);
                        }

                        break;
                }
            }
        }

        private static void IncludeOn(InputActionRebindingExtensions.RebindingOperation operation, InputDevice device,
            string path)
        {
            InputControl? control = InputControlPath.TryFindControl(device, path);
            if (control != null)
            {
                operation.WithControlsHavingToMatchPath(control.path);
            }
        }

        private RebindResult Check(RebindSlot slot, string path)
        {
            if (!Takes(slot, path))
            {
                return new RebindResult(RebindKind.Refused, slot, path);
            }

            if (Same(Current(slot), path))
            {
                return new RebindResult(RebindKind.Unchanged, slot, path);
            }

            RebindSlot? other = Holder(slot, path);
            return other != null ? Trade(slot, path, other) : new RebindResult(RebindKind.Bound, slot, path);
        }

        // What the slot taking a key other has would come to: Taken with every slot that moves, or Refused with the one
        // that cannot. Each mover sends the slots it clashes with where it goes the opposite way, until none is left:
        // between the two keys the clashing slots only change sides, and slots of one side did not clash before.
        private RebindResult Trade(RebindSlot slot, string path, RebindSlot other)
        {
            string old = Current(slot);
            var moved = new List<RebindSlot> { slot };
            for (int i = 0; i < moved.Count; i++)
            {
                RebindSlot mover = moved[i];
                string to = Same(Current(mover), old) ? path : old;
                if (!Takes(mover, to))
                {
                    return new RebindResult(RebindKind.Refused, slot, path, mover == slot ? null : mover);
                }

                foreach (RebindSlot met in _slots)
                {
                    if (met.Scheme == slot.Scheme && Same(Current(met), to) && !moved.Contains(met) && Clash(mover, met))
                    {
                        moved.Add(met);
                    }
                }
            }

            moved.RemoveAt(0);
            return new RebindResult(RebindKind.Taken, slot, path, other, moved);
        }

        // A key of the slot's own devices that nothing else needs; its own default whatever the exclusions say.
        private bool Takes(RebindSlot slot, string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return false;
            }

            if (Same(path, Default(slot)))
            {
                return true;
            }

            if (Matches(_options.ExcludedFor(NameOf(slot.Action)), path))
            {
                return false;
            }

            InputControlPath.ToHumanReadableString(path, out string? layout, out string? control);
            if (string.IsNullOrEmpty(layout) || string.IsNullOrEmpty(control))
            {
                return false;
            }

            if (slot.Scheme == ControlScheme.Pad)
            {
                return InputSystem.IsFirstLayoutBasedOnSecond(layout, "Gamepad") && !Same(path, _options.CancelButton) &&
                       !IsWholeStick(path) && !Matches(_options.PadExcluded, path);
            }

            if (InputSystem.IsFirstLayoutBasedOnSecond(layout, "Keyboard"))
            {
                return !Same(path, _options.CancelKey) && !Matches(_options.KeysExcluded, "<Keyboard>/" + control);
            }

            return InputSystem.IsFirstLayoutBasedOnSecond(layout, "Mouse") &&
                   Matches(_options.MouseButtons, "<Mouse>/" + control);
        }

        private IReadOnlyList<string> ExcludedFor(ControlScheme scheme) =>
            scheme == ControlScheme.Pad ? _options.PadExcluded : _options.KeysExcluded;

        private void Apply(RebindSlot slot, string path)
        {
            Override(slot.Action, slot.BindingIndex, path);
            Sync(slot);
        }

        private void Clear(RebindSlot slot) => Apply(slot, Default(slot));

        // The slot's followers take its key.
        private void Sync(RebindSlot slot)
        {
            if (!_followers.TryGetValue(slot, out List<FollowerBinding>? followers))
            {
                return;
            }

            string path = Current(slot);
            foreach (FollowerBinding follower in followers)
            {
                Override(follower.Action, follower.BindingIndex, path);
            }
        }

        // Changes only a key that differs: Unity resolves every binding of the asset again on each call.
        private static void Override(InputAction action, int bindingIndex, string path)
        {
            InputBinding binding = action.bindings[bindingIndex];
            if (Same(path, binding.path))
            {
                if (binding.hasOverrides)
                {
                    action.RemoveBindingOverride(bindingIndex);
                }
            }
            else if (!string.Equals(path, binding.overridePath, StringComparison.Ordinal))
            {
                action.ApplyBindingOverride(bindingIndex, path);
            }
        }

        // Whether some action of the one slot (its own or a follower's) is read with some action of the other.
        private bool Clash(RebindSlot slot, RebindSlot other)
        {
            foreach (InputAction a in ActionsOf(slot))
            {
                foreach (InputAction b in ActionsOf(other))
                {
                    if (!_options.AreApart(NameOf(a), NameOf(b), slot.Scheme))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private IEnumerable<InputAction> ActionsOf(RebindSlot slot)
        {
            yield return slot.Action;
            if (_followers.TryGetValue(slot, out List<FollowerBinding>? followers))
            {
                foreach (FollowerBinding follower in followers)
                {
                    yield return follower.Action;
                }
            }
        }

        // Of two slots that clash one goes back to its default, a kept key before a default one, and the look starts over:
        // the default may meet another kept key. Ends, as each step leaves one kept key fewer.
        private void ResetClashing(string source)
        {
            for (int i = 0; i < _slots.Count; i++)
            {
                RebindSlot slot = _slots[i];
                RebindSlot? other = Holder(slot, Current(slot));
                RebindSlot? reset = other == null ? null : !IsDefault(other) ? other : !IsDefault(slot) ? slot : null;
                if (reset == null)
                {
                    continue;
                }

                Debug.LogWarning($"[Input] {source}: {slot.Id} and {other} share {Current(slot)}; " +
                                 $"{reset.Id} goes back to {Default(reset)}");
                Clear(reset);
                i = -1;
            }
        }

        private static string NameOf(InputAction action) =>
            action.actionMap != null ? action.actionMap.name + "/" + action.name : action.name;

        private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        // A path that is one of the patterns; a pattern ending in * takes any control below it.
        private static bool Matches(IReadOnlyList<string> patterns, string path)
        {
            foreach (string pattern in patterns)
            {
                if (Matches(pattern, path))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool Matches(string pattern, string path) => pattern.EndsWith("*", StringComparison.Ordinal)
            ? path.StartsWith(pattern.Substring(0, pattern.Length - 1), StringComparison.OrdinalIgnoreCase)
            : Same(pattern, path);

        // A stick or the d-pad bound whole, or one of its axes (leftStick/x steers both ways), moves its action; no
        // button could stand in for it.
        private static bool IsWholeStick(string path)
        {
            foreach (string stick in new[] { "/leftStick", "/rightStick", "/dpad" })
            {
                if (path.EndsWith(stick, StringComparison.OrdinalIgnoreCase) ||
                    path.EndsWith(stick + "/x", StringComparison.OrdinalIgnoreCase) ||
                    path.EndsWith(stick + "/y", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        // Pairs each follower's bindings with its leader's slots, scheme by scheme (or the one named) in the asset's order.
        private static Dictionary<RebindSlot, List<FollowerBinding>> BuildFollowers(IInputActionCollection2 input,
            RebindOptions options, List<RebindSlot> slots)
        {
            var followers = new Dictionary<RebindSlot, List<FollowerBinding>>();
            var named = new HashSet<InputAction>();
            foreach (FollowRule follow in options.Followers)
            {
                InputAction leader = input.FindAction(follow.Leader, true);
                if (!IsRebindable(leader, slots))
                {
                    throw new ArgumentException($"{follow.Leader} is followed but not rebindable: name it in the actions");
                }

                foreach (string name in follow.Followers)
                {
                    InputAction action = input.FindAction(name, true);
                    if (IsRebindable(action, slots) || action == leader)
                    {
                        throw new ArgumentException($"{name} follows {follow.Leader} and has keys of its own: drop one");
                    }

                    if (!named.Add(action))
                    {
                        throw new ArgumentException($"{name} follows two actions: it may follow only one");
                    }

                    foreach (ControlScheme scheme in new[] { ControlScheme.Keys, ControlScheme.Pad })
                    {
                        if (follow.Scheme != null && follow.Scheme != scheme)
                        {
                            continue;
                        }

                        Pair(input, slots, leader, action, scheme, followers);
                    }
                }
            }

            return followers;
        }

        private static void Pair(IInputActionCollection2 input, List<RebindSlot> slots, InputAction leader,
            InputAction follower, ControlScheme scheme, Dictionary<RebindSlot, List<FollowerBinding>> followers)
        {
            var leading = new List<RebindSlot>();
            foreach (RebindSlot slot in slots)
            {
                if (slot.Action == leader && slot.Scheme == scheme)
                {
                    leading.Add(slot);
                }
            }

            List<int> bindings = KeyBindings(follower, scheme, InputMaps.GroupOf(input, scheme));
            if (bindings.Count != leading.Count)
            {
                throw new ArgumentException($"{NameOf(follower)} has {bindings.Count} {scheme} keys, " +
                                            $"{NameOf(leader)} it follows has {leading.Count}: give them the same keys");
            }

            for (int i = 0; i < bindings.Count; i++)
            {
                InputBinding binding = follower.bindings[bindings[i]];
                string? part = binding.isPartOfComposite ? binding.name : null;
                RebindSlot slot = leading[i];
                if (part != null && slot.Part != null && !Same(part, slot.Part))
                {
                    throw new ArgumentException($"{NameOf(follower)}'s {scheme} key {i + 1} is {part}, " +
                                                $"{NameOf(leader)}'s is {slot.Part}: put the parts in the same order");
                }

                if (!followers.TryGetValue(slot, out List<FollowerBinding>? list))
                {
                    followers[slot] = list = new List<FollowerBinding>();
                }

                list.Add(new FollowerBinding(follower, bindings[i]));
            }
        }

        private static bool IsRebindable(InputAction action, List<RebindSlot> slots)
        {
            foreach (RebindSlot slot in slots)
            {
                if (slot.Action == action)
                {
                    return true;
                }
            }

            return false;
        }

        // The bindings of the action that are one key of the scheme: what a slot is made of.
        private static List<int> KeyBindings(InputAction action, ControlScheme scheme, string? group)
        {
            var indices = new List<int>();
            for (int i = 0; i < action.bindings.Count; i++)
            {
                InputBinding binding = action.bindings[i];
                if (!binding.isComposite && !IsWholeStick(binding.path) && IsOfScheme(binding, scheme, group))
                {
                    indices.Add(i);
                }
            }

            return indices;
        }

        private static List<RebindSlot> BuildSlots(IInputActionCollection2 input, RebindOptions options)
        {
            var slots = new List<RebindSlot>();
            var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (ControlScheme scheme in new[] { ControlScheme.Keys, ControlScheme.Pad })
            {
                string? group = InputMaps.GroupOf(input, scheme);
                foreach (string name in options.Actions)
                {
                    InputAction action = input.FindAction(name, true);
                    foreach (int i in KeyBindings(action, scheme, group))
                    {
                        InputBinding binding = action.bindings[i];
                        string? part = binding.isPartOfComposite ? binding.name : null;
                        string id = action.name.ToLowerInvariant() + (part != null ? "." + part.ToLowerInvariant() : "") +
                                    (scheme == ControlScheme.Pad ? ".pad" : "");
                        int count = seen.TryGetValue(id, out int had) ? had + 1 : 1;
                        seen[id] = count;
                        slots.Add(new RebindSlot(count > 1 ? $"{id}.{count}" : id, action, i, scheme, part));
                    }
                }
            }

            return slots;
        }

        // By the default path, not the player's: a slot stays its scheme's whatever it is rebound to.
        private static bool IsOfScheme(InputBinding binding, ControlScheme scheme, string? group)
        {
            if (group != null && !string.IsNullOrEmpty(binding.groups))
            {
                return InputBinding.MaskByGroup(group).Matches(binding);
            }

            return !string.IsNullOrEmpty(binding.path) &&
                   InputMaps.SchemeOfLayout(InputControlPath.TryGetDeviceLayout(binding.path)) == scheme;
        }

        private readonly struct FollowerBinding
        {
            public readonly InputAction Action;
            public readonly int BindingIndex;

            public FollowerBinding(InputAction action, int bindingIndex)
            {
                Action = action;
                BindingIndex = bindingIndex;
            }
        }
    }
}
