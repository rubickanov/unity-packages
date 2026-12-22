using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Cysharp.Threading.Tasks;
using NUnit.Framework;
using R3;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;

namespace Rubickanov.Input.Tests
{
    public sealed class ControlBindingsTests : InputTestFixture
    {
        private static readonly RebindOptions Options = new("Gameplay/Move", "Gameplay/Jump", "Gameplay/Sprint",
            "Gameplay/Crouch", "Menu/Restart");

        private Keyboard _keyboard;
        private Mouse _mouse;
        private Gamepad _pad;
        private InputActionAsset _input;
        private InputActionMap _gameplay;
        private InputActionMap _menu;
        private InputBlocker _blocker;
        private ControlBindings _bindings;
        private int _changes;

        public override void Setup()
        {
            base.Setup();
            _keyboard = InputSystem.AddDevice<Keyboard>();
            _mouse = InputSystem.AddDevice<Mouse>();
            _pad = InputSystem.AddDevice<Gamepad>();
            _input = TestInput.Create();
            _gameplay = _input.FindActionMap("Gameplay", true);
            _menu = _input.FindActionMap("Menu", true);
            _blocker = new InputBlocker(_input);
            _bindings = new ControlBindings(_input, _blocker, Options);
            _bindings.Changed.Subscribe(_ => _changes++);
            _changes = 0;
        }

        public override void TearDown()
        {
            _bindings.Dispose();
            _blocker.Dispose();
            TestInput.Destroy(_input);
            base.TearDown();
        }

        [Test]
        public void Slots_RebindableActions_OnePerKeyAndScheme()
        {
            string[] ids = _bindings.Slots.Select(slot => slot.Id).ToArray();

            Assert.That(ids, Is.EqualTo(new[]
            {
                "move.up", "move.down", "move.left", "move.right", "jump", "sprint", "crouch", "restart",
                "jump.pad", "sprint.pad", "crouch.pad", "restart.pad",
            }), "keyboard's first; no button stands in for a stick bound whole");
            Assert.That(_bindings.Find("JUMP.PAD").Scheme, Is.EqualTo(ControlScheme.Pad));
            Assert.That(_bindings.Find("move.up").Part, Is.EqualTo("Up"));
            Assert.That(_bindings.Find("interact"), Is.Null, "not rebindable");
        }

        [Test]
        public void Slots_AStickAxisBoundAlone_IsNoSlot()
        {
            var asset = ScriptableObject.CreateInstance<InputActionAsset>();
            try
            {
                InputAction steer = asset.AddActionMap("Vehicle")
                    .AddAction("Steer", InputActionType.Value, expectedControlLayout: "Axis");
                steer.AddBinding("<Gamepad>/leftStick/x");
                steer.AddCompositeBinding("1DAxis").With("Negative", "<Keyboard>/a").With("Positive", "<Keyboard>/d");
                using var blocker = new InputBlocker(asset);
                using var bindings = new ControlBindings(asset, blocker, new RebindOptions("Vehicle/Steer"));

                Assert.That(bindings.Slots.Select(slot => slot.Id), Is.EqualTo(new[] { "steer.negative", "steer.positive" }),
                    "a button would steer one way only");
            }
            finally
            {
                TestInput.Destroy(asset);
            }
        }

        [Test]
        public void Slots_TwoBindingsOfOneScheme_TheSecondGetsANumber()
        {
            using var bindings = new ControlBindings(_input, _blocker, new RebindOptions("Menu/Submit"));

            Assert.That(bindings.Slots.Select(slot => slot.Id), Is.EqualTo(new[] { "submit", "submit.2", "submit.pad" }));
        }

        [Test]
        public void Slots_NoControlSchemes_GoByTheDeviceOfEachPath()
        {
            InputActionAsset bare = TestInput.Create(schemes: false);
            try
            {
                using var blocker = new InputBlocker(bare);
                using var bindings = new ControlBindings(bare, blocker, Options);

                Assert.That(bindings.Find("jump").Scheme, Is.EqualTo(ControlScheme.Keys));
                Assert.That(bindings.Find("jump.pad").Scheme, Is.EqualTo(ControlScheme.Pad));
                Assert.That(bindings.Slots.Count, Is.EqualTo(_bindings.Slots.Count));
            }
            finally
            {
                TestInput.Destroy(bare);
            }
        }

        [Test]
        public void ListenAsync_KeyPressed_BindsItAndSaysSo()
        {
            RebindResult result = Listen("jump", () => Press(_keyboard.fKey));

            Assert.That(result.Kind, Is.EqualTo(RebindKind.Bound));
            Assert.That(_bindings.Current(Slot("jump")), Is.EqualTo("<Keyboard>/f"));
            Assert.That(_changes, Is.EqualTo(1));
            Assert.That(_gameplay.enabled && _menu.enabled, Is.True, "the maps are back");
            Assert.That(_bindings.IsListening, Is.False);
        }

        [Test]
        public void ListenAsync_WhileListening_EveryMapIsBlocked()
        {
            UniTask<RebindResult> task = _bindings.ListenAsync(Slot("jump"), CancellationToken.None);

            Assert.That(_bindings.IsListening, Is.True);
            Assert.That(_gameplay.enabled || _menu.enabled, Is.False);

            Press(_keyboard.escapeKey);
            Assert.That(task.Status, Is.EqualTo(UniTaskStatus.Succeeded));
        }

        [Test]
        public void ListenAsync_EscOrStart_BacksOut()
        {
            Assert.That(Listen("jump", () => Press(_keyboard.escapeKey)).Kind, Is.EqualTo(RebindKind.Cancelled));
            Release(_keyboard.escapeKey);
            Assert.That(Listen("jump", () => Press(_pad.startButton)).Kind, Is.EqualTo(RebindKind.Cancelled),
                "a keyboard slot too");

            Assert.That(_bindings.Current(Slot("jump")), Is.EqualTo("<Keyboard>/space"));
            Assert.That(_gameplay.enabled && _menu.enabled, Is.True);
            Assert.That(_changes, Is.EqualTo(0));
        }

        [Test]
        public void ListenAsync_MouseMoving_NeverBindsItsButtonsDo()
        {
            UniTask<RebindResult> task = _bindings.ListenAsync(Slot("jump"), CancellationToken.None);
            Set(_mouse.delta, new Vector2(50f, 20f));
            Set(_mouse.position, new Vector2(400f, 300f));
            Set(_mouse.scroll, new Vector2(0f, 120f));
            Settle();
            Assert.That(task.Status, Is.EqualTo(UniTaskStatus.Pending));

            Press(_mouse.rightButton);
            Settle();

            Assert.That(task.GetAwaiter().GetResult().Kind, Is.EqualTo(RebindKind.Bound));
            Assert.That(_bindings.Current(Slot("jump")), Is.EqualTo("<Mouse>/rightButton"));
        }

        [Test]
        public void ListenAsync_KeyboardSlot_TakesNoPadButton()
        {
            UniTask<RebindResult> task = _bindings.ListenAsync(Slot("jump"), CancellationToken.None);
            Press(_pad.buttonSouth);
            Settle();
            Assert.That(task.Status, Is.EqualTo(UniTaskStatus.Pending));

            Press(_keyboard.gKey);
            Settle();

            Assert.That(_bindings.Current(Slot("jump")), Is.EqualTo("<Keyboard>/g"));
        }

        [Test]
        public void ListenAsync_PadSlot_TakesOnlyThePad()
        {
            RebindSlot slot = Slot("jump.pad");

            UniTask<RebindResult> task = _bindings.ListenAsync(slot, CancellationToken.None);
            Press(_keyboard.fKey);
            Settle();
            Assert.That(task.Status, Is.EqualTo(UniTaskStatus.Pending));

            Press(_pad.buttonNorth);
            Settle();

            Assert.That(task.GetAwaiter().GetResult().Kind, Is.EqualTo(RebindKind.Bound));
            Assert.That(_bindings.Current(slot), Is.EqualTo("<Gamepad>/buttonNorth"));
            Assert.That(_bindings.Current(Slot("jump")), Is.EqualTo("<Keyboard>/space"));
        }

        [Test]
        public void Swap_TakenKey_ChangesNothingUntilThePlayerAgrees()
        {
            RebindResult taken = Listen("jump", () => Press(_keyboard.leftShiftKey));

            Assert.That(taken.Kind, Is.EqualTo(RebindKind.Taken));
            Assert.That(taken.Other, Is.SameAs(Slot("sprint")));
            Assert.That(_bindings.Current(Slot("jump")), Is.EqualTo("<Keyboard>/space"));
            Assert.That(_bindings.Current(Slot("sprint")), Is.EqualTo("<Keyboard>/leftShift"));
            Assert.That(_changes, Is.EqualTo(0));

            RebindResult swapped = _bindings.Swap(taken);

            Assert.That(swapped.Kind, Is.EqualTo(RebindKind.Bound));
            Assert.That(swapped.Other, Is.SameAs(Slot("sprint")));
            Assert.That(_bindings.Current(Slot("jump")), Is.EqualTo("<Keyboard>/leftShift"));
            Assert.That(_bindings.Current(Slot("sprint")), Is.EqualTo("<Keyboard>/space"));
            Assert.That(_changes, Is.EqualTo(1), "one change for both");
        }

        [Test]
        public void Swap_KeyFreedSince_BindsAsSetWould()
        {
            RebindResult taken = _bindings.Set(Slot("jump"), "<Keyboard>/leftShift");
            _bindings.Set(Slot("sprint"), "<Keyboard>/k");

            RebindResult result = _bindings.Swap(taken);

            Assert.That(result.Kind, Is.EqualTo(RebindKind.Bound));
            Assert.That(result.Other, Is.Null);
            Assert.That(_bindings.Current(Slot("jump")), Is.EqualTo("<Keyboard>/leftShift"));
        }

        [Test]
        public void Swap_ASlotThatSharedTheOldKeyInTheWay_TakesTheNewOneToo()
        {
            RebindOptions options = new RebindOptions("Gameplay/Interact", "Desk/Take", "Menu/Restart").Apart("Gameplay", "Desk");
            using var bindings = new ControlBindings(_input, _blocker, options);
            RebindSlot interact = bindings.Find("interact");
            RebindSlot take = bindings.Find("take");
            RebindSlot restart = bindings.Find("restart");

            RebindResult taken = bindings.Set(interact, "<Keyboard>/r");
            Assert.That(taken.Other, Is.SameAs(restart));
            Assert.That(taken.Others, Is.EquivalentTo(new[] { restart, take }), "said before the player agrees");

            RebindResult swapped = bindings.Swap(taken);

            Assert.That(swapped.Kind, Is.EqualTo(RebindKind.Bound));
            Assert.That(swapped.Others, Is.EquivalentTo(new[] { restart, take }));
            Assert.That(bindings.Current(interact), Is.EqualTo("<Keyboard>/r"));
            Assert.That(bindings.Current(restart), Is.EqualTo("<Keyboard>/e"));
            Assert.That(bindings.Current(take), Is.EqualTo("<Keyboard>/r"), "E is restart's now, read with the desk");

            string json = bindings.ToJson();
            bindings.LoadJson(json);
            Assert.That(bindings.ToJson(), Is.EqualTo(json), "a load takes nothing back");
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void Swap_TwoSlotsHaveTheKey_BothTakeTheOldOne()
        {
            RebindOptions options = new RebindOptions("Gameplay/Interact", "Desk/Take", "Menu/Restart").Apart("Gameplay", "Desk");
            using var bindings = new ControlBindings(_input, _blocker, options);

            bindings.Swap(bindings.Set(bindings.Find("restart"), "<Keyboard>/e"));

            Assert.That(bindings.Current(bindings.Find("restart")), Is.EqualTo("<Keyboard>/e"));
            Assert.That(bindings.Current(bindings.Find("interact")), Is.EqualTo("<Keyboard>/r"));
            Assert.That(bindings.Current(bindings.Find("take")), Is.EqualTo("<Keyboard>/r"));
        }

        [Test]
        public void Set_KeyOfASlotThatCannotTakeTheOldOne_RefusedAndNamesIt()
        {
            RebindOptions options = new RebindOptions("Gameplay/Jump", "Gameplay/Sprint")
                .Exclude("Gameplay/Sprint", "<Keyboard>/space");
            using var bindings = new ControlBindings(_input, _blocker, options);

            RebindResult result = bindings.Set(bindings.Find("jump"), "<Keyboard>/leftShift");

            Assert.That(result.Kind, Is.EqualTo(RebindKind.Refused), "no question whose yes could not be kept");
            Assert.That(result.Other, Is.SameAs(bindings.Find("sprint")));
            Assert.That(bindings.Current(bindings.Find("jump")), Is.EqualTo("<Keyboard>/space"));
        }

        [Test]
        public void Exclude_ThatActionsSlotsOnly()
        {
            RebindOptions options = new RebindOptions("Gameplay/Jump", "Gameplay/Sprint").Exclude("Gameplay/Jump", "<Keyboard>/f");
            using var bindings = new ControlBindings(_input, _blocker, options);

            Assert.That(bindings.Set(bindings.Find("jump"), "<Keyboard>/f").Kind, Is.EqualTo(RebindKind.Refused));
            Assert.That(bindings.Set(bindings.Find("sprint"), "<Keyboard>/f").Kind, Is.EqualTo(RebindKind.Bound));
        }

        [Test]
        public void DefaultAmongTheExcluded_ItsSlotAloneTakesItBack()
        {
            InputActionAsset asset = OneButton("Talk", "<Gamepad>/dpad/down");
            try
            {
                using var blocker = new InputBlocker(asset);
                using var bindings = new ControlBindings(asset, blocker, new RebindOptions("Voice/Talk"));
                RebindSlot talk = bindings.Find("talk.pad");
                bindings.Set(talk, "<Gamepad>/buttonNorth");
                Assert.That(bindings.Set(talk, "<Gamepad>/dpad/left").Kind, Is.EqualTo(RebindKind.Refused));

                UniTask<RebindResult> task = bindings.ListenAsync(talk, CancellationToken.None);
                Press(_pad.dpad.down);
                Settle();

                Assert.That(task.GetAwaiter().GetResult().Kind, Is.EqualTo(RebindKind.Bound), "pressed");
                Assert.That(bindings.IsDefault(talk), Is.True);
            }
            finally
            {
                TestInput.Destroy(asset);
            }
        }

        [TestCase("Button")]
        [TestCase("Axis")]
        [TestCase("")]
        public void ListenAsync_DpadLetIn_BindsItsWay(string control)
        {
            InputActionAsset asset = OneButton("Throttle", "<Gamepad>/rightTrigger", control);
            try
            {
                using var blocker = new InputBlocker(asset);
                using var bindings = new ControlBindings(asset, blocker, new RebindOptions("Voice/Throttle")
                {
                    PadExcluded = new[] { "<Gamepad>/leftStick/*", "<Gamepad>/rightStick/*" },
                });
                RebindSlot slot = bindings.Find("throttle.pad");

                UniTask<RebindResult> task = bindings.ListenAsync(slot, CancellationToken.None);
                Press(_pad.dpad.left);
                Settle();

                Assert.That(task.GetAwaiter().GetResult().Kind, Is.EqualTo(RebindKind.Bound));
                Assert.That(bindings.Current(slot), Is.EqualTo("<Gamepad>/dpad/left"), "not the d-pad whole nor its axis");
            }
            finally
            {
                TestInput.Destroy(asset);
            }
        }

        private static InputActionAsset OneButton(string name, string button, string control = "Button")
        {
            var asset = ScriptableObject.CreateInstance<InputActionAsset>();
            asset.AddActionMap("Voice").AddAction(name, control == "Button" ? InputActionType.Button : InputActionType.Value,
                expectedControlLayout: control).AddBinding(button);
            return asset;
        }

        [Test]
        public void Set_OneWayOfAComposite_ChangesAlone()
        {
            Assert.That(_bindings.Set(Slot("move.up"), "<Keyboard>/i").Kind, Is.EqualTo(RebindKind.Bound));

            Assert.That(_bindings.Current(Slot("move.up")), Is.EqualTo("<Keyboard>/i"));
            Assert.That(_bindings.Current(Slot("move.down")), Is.EqualTo("<Keyboard>/s"));
        }

        [Test]
        public void Set_DirectionOfAStickOrDpad_RefusedByAPadSlot()
        {
            foreach (string path in new[] { "<Gamepad>/leftStick/up", "<Gamepad>/rightStick/left", "<Gamepad>/dpad/up" })
            {
                Assert.That(_bindings.Set(Slot("jump.pad"), path).Kind, Is.EqualTo(RebindKind.Refused), path);
            }

            Assert.That(_bindings.Set(Slot("jump.pad"), "<Gamepad>/leftStickPress").Kind, Is.Not.EqualTo(RebindKind.Refused));
        }

        [Test]
        public void Set_SameKeyOrAnotherDevices_UnchangedOrRefused()
        {
            Assert.That(_bindings.Set(Slot("jump"), "<Keyboard>/space").Kind, Is.EqualTo(RebindKind.Unchanged));
            Assert.That(_bindings.Set(Slot("jump"), "<Gamepad>/buttonSouth").Kind, Is.EqualTo(RebindKind.Refused));
            Assert.That(_bindings.Set(Slot("jump"), "<Keyboard>/escape").Kind, Is.EqualTo(RebindKind.Refused));
            Assert.That(_bindings.Set(Slot("jump"), "<Mouse>/delta").Kind, Is.EqualTo(RebindKind.Refused));
            Assert.That(_bindings.Set(Slot("jump.pad"), "<Gamepad>/start").Kind, Is.EqualTo(RebindKind.Refused));
            Assert.That(_changes, Is.EqualTo(0));
        }

        [Test]
        public void Reset_DefaultTakenByAnotherSlot_ComesBackTaken()
        {
            _bindings.Set(Slot("jump"), "<Keyboard>/f");
            Assert.That(_bindings.Reset(Slot("jump")).Kind, Is.EqualTo(RebindKind.Bound));
            Assert.That(_bindings.IsDefault(Slot("jump")), Is.True);

            _bindings.Set(Slot("jump"), "<Keyboard>/f");
            _bindings.Set(Slot("sprint"), "<Keyboard>/space");
            RebindResult reset = _bindings.Reset(Slot("jump"));
            Assert.That(reset.Kind, Is.EqualTo(RebindKind.Taken));
            Assert.That(reset.Other, Is.SameAs(Slot("sprint")));

            _bindings.ResetAll();
            foreach (RebindSlot slot in _bindings.Slots)
            {
                Assert.That(_bindings.IsDefault(slot), Is.True, slot.Id);
            }
        }

        [Test]
        public void ResetAll_Scheme_LeavesTheOtherSchemesKeys()
        {
            _bindings.Set(Slot("jump"), "<Keyboard>/f");
            _bindings.Set(Slot("move.up"), "<Keyboard>/i");
            _bindings.Set(Slot("jump.pad"), "<Gamepad>/buttonNorth");

            _bindings.ResetAll(ControlScheme.Keys);

            Assert.That(_bindings.IsDefault(Slot("jump")), Is.True);
            Assert.That(_bindings.IsDefault(Slot("move.up")), Is.True);
            Assert.That(_bindings.Current(Slot("jump.pad")), Is.EqualTo("<Gamepad>/buttonNorth"));

            _bindings.Set(Slot("jump"), "<Keyboard>/f");
            _bindings.ResetAll(ControlScheme.Pad);

            Assert.That(_bindings.IsDefault(Slot("jump.pad")), Is.True);
            Assert.That(_bindings.Current(Slot("jump")), Is.EqualTo("<Keyboard>/f"));
        }

        [Test]
        public void ToJson_ChangedKeys_OnlyThoseBySlotId()
        {
            Assert.That(_bindings.ToJson(), Is.EqualTo("{\n  \"format\": 1,\n  \"keys\": {}\n}\n"));

            _bindings.Set(Slot("jump"), "<Keyboard>/f");
            _bindings.Set(Slot("jump.pad"), "<Gamepad>/buttonNorth");

            Assert.That(_bindings.ToJson(), Is.EqualTo(
                "{\n  \"format\": 1,\n  \"keys\": {\n    \"jump\": \"<Keyboard>/f\",\n    \"jump.pad\": \"<Gamepad>/buttonNorth\"\n  }\n}\n"));
        }

        [Test]
        public void LoadJson_WhatToJsonWrote_GivesTheKeysBack()
        {
            _bindings.Set(Slot("jump"), "<Keyboard>/f");
            _bindings.Set(Slot("move.up"), "<Keyboard>/i");
            string json = _bindings.ToJson();
            InputActionAsset input = TestInput.Create();
            try
            {
                using var blocker = new InputBlocker(input);
                using var again = new ControlBindings(input, blocker, Options);

                again.LoadJson(json);

                Assert.That(again.Current(again.Find("jump")), Is.EqualTo("<Keyboard>/f"));
                Assert.That(input.FindAction("Gameplay/Move").bindings[1].effectivePath, Is.EqualTo("<Keyboard>/i"));
                Assert.That(again.ToJson(), Is.EqualTo(json));
            }
            finally
            {
                TestInput.Destroy(input);
            }
        }

        [Test]
        public void MapsApart_ShareAKey_NoClashNorOnLoad()
        {
            RebindOptions apart = new RebindOptions("Gameplay/Jump", "Menu/Restart").Apart("Gameplay", "Menu");
            using var bindings = new ControlBindings(_input, _blocker, apart);

            Assert.That(_bindings.Set(Slot("restart"), "<Keyboard>/space").Kind, Is.EqualTo(RebindKind.Taken),
                "maps not said apart clash");
            Assert.That(bindings.Set(bindings.Find("restart"), "<Keyboard>/space").Kind, Is.EqualTo(RebindKind.Bound));
            string json = bindings.ToJson();

            using var again = new ControlBindings(_input, _blocker, apart);
            again.LoadJson(json);
            Assert.That(again.Current(again.Find("restart")), Is.EqualTo("<Keyboard>/space"), "a load keeps them");
            Assert.That(again.Current(again.Find("jump")), Is.EqualTo("<Keyboard>/space"));
        }

        [Test]
        public void ActionsApart_ShareAKey_OthersOfTheirMapStillClash()
        {
            RebindOptions apart = new RebindOptions("Gameplay/Jump", "Gameplay/Sprint", "Gameplay/Crouch")
                .Apart("Gameplay/Jump", "Gameplay/Sprint, Gameplay/Interact");
            using var bindings = new ControlBindings(_input, _blocker, apart);

            Assert.That(bindings.Set(bindings.Find("sprint"), "<Keyboard>/space").Kind, Is.EqualTo(RebindKind.Bound));
            Assert.That(bindings.Set(bindings.Find("crouch"), "<Keyboard>/space").Kind, Is.EqualTo(RebindKind.Taken));
        }

        [Test]
        public void ActionsApart_OneScheme_TheOtherSchemesKeysClash()
        {
            RebindOptions apart = new RebindOptions("Gameplay/Jump", "Menu/Restart").Apart(ControlScheme.Pad, "Gameplay", "Menu");
            using var bindings = new ControlBindings(_input, _blocker, apart);

            Assert.That(bindings.Set(bindings.Find("restart.pad"), "<Gamepad>/buttonSouth").Kind, Is.EqualTo(RebindKind.Bound));
            Assert.That(bindings.Set(bindings.Find("restart"), "<Keyboard>/space").Kind, Is.EqualTo(RebindKind.Taken));
        }

        [Test]
        public void Follow_LeaderChangedAnyWay_FollowerTakesItsKey()
        {
            RebindOptions options = new RebindOptions("Gameplay/Interact", "Gameplay/Jump").Follow("Gameplay/Interact", "Desk/Take");
            using var bindings = new ControlBindings(_input, _blocker, options);
            InputAction take = _input.FindAction("Desk/Take", true);

            bindings.Set(bindings.Find("interact"), "<Keyboard>/f");
            Assert.That(take.bindings[0].effectivePath, Is.EqualTo("<Keyboard>/f"));
            Assert.That(bindings.Slots.Select(slot => slot.Id), Has.None.StartsWith("take"), "no slot of its own");
            Assert.That(bindings.ToJson(), Does.Not.Contain("take"));

            RebindResult taken = bindings.Set(bindings.Find("interact"), "<Keyboard>/space");
            bindings.Swap(taken);
            Assert.That(take.bindings[0].effectivePath, Is.EqualTo("<Keyboard>/space"), "a swap");

            bindings.Set(bindings.Find("interact.pad"), "<Gamepad>/buttonNorth");
            Assert.That(take.bindings[1].effectivePath, Is.EqualTo("<Gamepad>/buttonNorth"), "each scheme its own");

            bindings.ResetAll();
            Assert.That(take.bindings[0].effectivePath, Is.EqualTo("<Keyboard>/e"));
            Assert.That(take.bindings[1].effectivePath, Is.EqualTo("<Gamepad>/buttonWest"));

            bindings.LoadJson("{ \"format\": 1, \"keys\": { \"interact\": \"<Keyboard>/g\" } }");
            Assert.That(take.bindings[0].effectivePath, Is.EqualTo("<Keyboard>/g"), "a load");

            bindings.Set(bindings.Find("interact"), "<Keyboard>/h");
            take.RemoveAllBindingOverrides();
            using var made = new ControlBindings(_input, _blocker, options);
            Assert.That(take.bindings[0].effectivePath, Is.EqualTo("<Keyboard>/h"), "made over keys already set");
        }

        [Test]
        public void Follow_OneScheme_TheOtherKeepsItsOwnKeys()
        {
            RebindOptions options = new RebindOptions("Gameplay/Interact", "Gameplay/Jump")
                .Follow("Gameplay/Interact", ControlScheme.Keys, "Desk/Take");
            using var bindings = new ControlBindings(_input, _blocker, options);
            InputAction take = _input.FindAction("Desk/Take", true);

            bindings.Set(bindings.Find("interact"), "<Keyboard>/f");
            bindings.Set(bindings.Find("interact.pad"), "<Gamepad>/buttonNorth");

            Assert.That(take.bindings[0].effectivePath, Is.EqualTo("<Keyboard>/f"));
            Assert.That(take.bindings[1].effectivePath, Is.EqualTo("<Gamepad>/buttonWest"), "the pad's own");
        }

        [Test]
        public void Follow_FollowersKey_ClashesAsItsLeaders()
        {
            RebindOptions options = new RebindOptions("Gameplay/Interact", "Menu/Restart")
                .Apart("Gameplay", "Menu")
                .Follow("Gameplay/Interact", "Desk/Take");
            using var bindings = new ControlBindings(_input, _blocker, options);

            RebindResult result = bindings.Set(bindings.Find("restart"), "<Keyboard>/e");

            Assert.That(result.Kind, Is.EqualTo(RebindKind.Taken), "Desk is read with Menu though Gameplay is not");
            Assert.That(result.Other, Is.SameAs(bindings.Find("interact")));
        }

        [Test]
        public void Follow_FollowersKeysUnlikeTheLeaders_Throws()
        {
            RebindOptions options = new RebindOptions("Gameplay/Jump").Follow("Gameplay/Jump", "Gameplay/Move");

            Assert.That(() => new ControlBindings(_input, _blocker, options),
                Throws.ArgumentException.With.Message.Contains("Gameplay/Move has 4 Keys keys"));
        }

        [Test]
        public void LoadJson_SlotTheJsonLeavesOut_GoesBackToItsDefault()
        {
            _bindings.Set(Slot("sprint"), "<Keyboard>/k");

            _bindings.LoadJson("{ \"format\": 1, \"keys\": { \"jump\": \"<Keyboard>/f\" } }");

            Assert.That(_bindings.IsDefault(Slot("sprint")), Is.True);
            Assert.That(_bindings.Current(Slot("jump")), Is.EqualTo("<Keyboard>/f"));
        }

        [Test]
        public void LoadJson_NotTheKeysJson_ThrowsAndChangesNothing()
        {
            _bindings.Set(Slot("jump"), "<Keyboard>/f");

            Assert.Throws<FormatException>(() => _bindings.LoadJson("{ \"format\": 1, \"keys\": "));
            Assert.Throws<FormatException>(() => _bindings.LoadJson("{ \"format\": 2, \"keys\": {} }"));
            Assert.Throws<FormatException>(() => _bindings.LoadJson("[1, 2]"));

            Assert.That(_bindings.Current(Slot("jump")), Is.EqualTo("<Keyboard>/f"));
        }

        [Test]
        public void LoadJson_UnknownSlotOrKeyTheSlotRefuses_Dropped()
        {
            LogAssert.Expect(LogType.Warning, new Regex("no key is called nope"));
            LogAssert.Expect(LogType.Warning, new Regex("is not a key crouch takes"));

            _bindings.LoadJson("{ \"format\": 1, \"other\": [true, null, 1.5e3], " +
                               "\"keys\": { \"nope\": \"<Keyboard>/x\", \"crouch\": \"<Gamepad>/buttonSouth\" } }");

            Assert.That(_bindings.Current(Slot("crouch")), Is.EqualTo("<Keyboard>/leftCtrl"));
        }

        [Test]
        public void LoadJson_KeyThatIsNoText_DroppedAlone()
        {
            LogAssert.Expect(LogType.Warning, new Regex("no text is not a key crouch takes"));

            _bindings.LoadJson("{ \"format\": 1, \"keys\": { \"crouch\": null, \"jump\": \"<Keyboard>/f\" } }");

            Assert.That(_bindings.IsDefault(Slot("crouch")), Is.True);
            Assert.That(_bindings.Current(Slot("jump")), Is.EqualTo("<Keyboard>/f"));
        }

        [Test]
        public void LoadJson_SavedKeyOnAnothersDefault_OnlyThatKeyGoesBack()
        {
            LogAssert.Expect(LogType.Warning, new Regex("share <Keyboard>/space; crouch goes back to <Keyboard>/leftCtrl"));

            _bindings.LoadJson("{ \"format\": 1, \"keys\": { \"crouch\": \"<Keyboard>/space\", \"move.up\": " +
                               "\"<Keyboard>/i\", \"jump.pad\": \"<Gamepad>/buttonNorth\" } }");

            Assert.That(_bindings.Current(Slot("crouch")), Is.EqualTo("<Keyboard>/leftCtrl"), "space is jump's");
            Assert.That(_bindings.Current(Slot("move.up")), Is.EqualTo("<Keyboard>/i"));
            Assert.That(_bindings.Current(Slot("jump.pad")), Is.EqualTo("<Gamepad>/buttonNorth"));
            Assert.That(_changes, Is.EqualTo(0), "loading is not a change to keep");
        }

        [Test]
        public void LoadJson_AKeyGoneBackMeetsAnother_ThatGoesBackToo()
        {
            LogAssert.Expect(LogType.Warning, new Regex("sprint goes back to <Keyboard>/leftShift"));
            LogAssert.Expect(LogType.Warning, new Regex("jump goes back to <Keyboard>/space"));

            _bindings.LoadJson("{ \"format\": 1, \"keys\": { \"jump\": \"<Keyboard>/leftShift\", \"sprint\": " +
                               "\"<Keyboard>/r\", \"crouch\": \"<Keyboard>/k\" } }");

            Assert.That(_bindings.IsDefault(Slot("jump")) && _bindings.IsDefault(Slot("sprint")), Is.True, "R is restart's");
            Assert.That(_bindings.Current(Slot("crouch")), Is.EqualTo("<Keyboard>/k"));
        }

        [Test]
        public void LoadJson_EscapedText_ReadsTheStrings()
        {
            _bindings.LoadJson("{\"keys\":{\"j\\u0075mp\":\"<Keyboard>\\/f\"},\"format\":1}");

            Assert.That(_bindings.Current(Slot("jump")), Is.EqualTo("<Keyboard>/f"));
        }

        [Test]
        public void ListenAsync_CalledOff_LetsTheKeysThrough()
        {
            using var cancel = new CancellationTokenSource();
            UniTask<RebindResult> task = _bindings.ListenAsync(Slot("jump"), cancel.Token);

            cancel.Cancel();

            Assert.That(task.GetAwaiter().GetResult().Kind, Is.EqualTo(RebindKind.Cancelled));
            Assert.That(_bindings.IsListening, Is.False);
            Assert.That(_gameplay.enabled && _menu.enabled, Is.True);

            Press(_keyboard.spaceKey);
            Assert.That(_input.FindAction("Gameplay/Jump").WasPressedThisFrame(), Is.True,
                "the operation no longer swallows it");
        }

        [Test]
        public void ListenAsync_AlreadyListening_Throws()
        {
            UniTask<RebindResult> first = _bindings.ListenAsync(Slot("jump"), CancellationToken.None);

            Assert.Throws<InvalidOperationException>(() => _bindings.ListenAsync(Slot("sprint"), CancellationToken.None));
            Press(_keyboard.escapeKey);
            Assert.That(first.Status, Is.EqualTo(UniTaskStatus.Succeeded));
        }

        [Test]
        public void ListenAsync_Disposed_CancelsTheListening()
        {
            UniTask<RebindResult> task = _bindings.ListenAsync(Slot("jump"), CancellationToken.None);

            _bindings.Dispose();

            Assert.That(task.GetAwaiter().GetResult().Kind, Is.EqualTo(RebindKind.Cancelled));
            Assert.That(_gameplay.enabled && _menu.enabled, Is.True);
        }

        private RebindSlot Slot(string id) => _bindings.Find(id);

        // Starts listening, presses, lets the operation's wait for a stronger control pass.
        private RebindResult Listen(string id, Action press)
        {
            UniTask<RebindResult> task = _bindings.ListenAsync(Slot(id), CancellationToken.None);
            press();
            Settle();
            Assert.That(task.Status, Is.EqualTo(UniTaskStatus.Succeeded));
            return task.GetAwaiter().GetResult();
        }

        private void Settle()
        {
            currentTime += 1.0;
            InputSystem.Update();
        }
    }
}
