using System; using System.Collections.Generic; using UnityEngine; using UnityEngine.InputSystem; using UnityEngine.InputSystem.LowLevel;
/// Remappable keyboard and gamepad bindings, saved in PlayerPrefs. Gameplay asks Controls instead of reading keys directly.
/// Arrow keys always move as well as the movement binding; the sticks and triggers stay fixed.
public enum Act { Forward, Back, Left, Right, Run, Jump, Use, Drive, Phone, Map, Minimap, SkipTime, Weather, Brake, Horn, Camera, Siren, Rotate, Remove, Photo }
public static class Controls {
    public const int None=-1;
    public static readonly (Act a,string name,Key key,int pad)[] Defaults={
        (Act.Forward,"Walk forward / accelerate",Key.W,None),(Act.Back,"Walk back / reverse",Key.S,None),(Act.Left,"Step left / steer left",Key.A,None),(Act.Right,"Step right / steer right",Key.D,None),
        (Act.Run,"Jog",Key.LeftShift,(int)GamepadButton.LeftStick),(Act.Jump,"Jump",Key.Space,(int)GamepadButton.South),(Act.Use,"Use / talk / buy / machine action",Key.E,(int)GamepadButton.West),
        (Act.Drive,"Get in or out of a vehicle",Key.F,(int)GamepadButton.North),(Act.Phone,"Phone",Key.J,(int)GamepadButton.DpadUp),(Act.Map,"Map",Key.M,(int)GamepadButton.Select),
        (Act.Minimap,"Show or hide the minimap",Key.N,None),(Act.Photo,"Photo mode",Key.P,None),(Act.SkipTime,"Skip ahead three hours",Key.T,None),(Act.Weather,"Change the weather",Key.Y,None),
        (Act.Brake,"Handbrake",Key.Space,(int)GamepadButton.South),(Act.Horn,"Horn",Key.H,(int)GamepadButton.LeftStick),(Act.Camera,"Switch driving camera",Key.C,(int)GamepadButton.RightStick),
        (Act.Siren,"Siren (emergency vehicles)",Key.G,(int)GamepadButton.DpadDown),(Act.Rotate,"Rotate furniture / raise or lower implement",Key.R,(int)GamepadButton.RightShoulder),(Act.Remove,"Pick up furniture / farm tool action",Key.X,(int)GamepadButton.East)};
    static readonly Dictionary<Act,Key> keys=new(); static readonly Dictionary<Act,int> pads=new();
    static void Load(){ if(keys.Count>0) return; foreach(var d in Defaults){ keys[d.a]=(Key)PlayerPrefs.GetInt("key_"+d.a,(int)d.key); pads[d.a]=PlayerPrefs.GetInt("pad_"+d.a,d.pad); } }
    public static Key KeyOf(Act a){ Load(); return keys[a]; } public static int PadOf(Act a){ Load(); return pads[a]; }
    public static void SetKey(Act a,Key k){ Load(); keys[a]=k; PlayerPrefs.SetInt("key_"+a,(int)k); }
    public static void SetPad(Act a,int b){ Load(); pads[a]=b; PlayerPrefs.SetInt("pad_"+a,b); }
    public static void Reset(){ foreach(var d in Defaults){ PlayerPrefs.DeleteKey("key_"+d.a); PlayerPrefs.DeleteKey("pad_"+d.a); } keys.Clear(); pads.Clear(); Load(); }
    static UnityEngine.InputSystem.Controls.KeyControl K(Act a){ var k=Keyboard.current; var key=KeyOf(a); return k==null||key==Key.None?null:k[key]; }
    static UnityEngine.InputSystem.Controls.ButtonControl P(Act a){ var g=Gamepad.current; int b=PadOf(a); return g==null||b<0?null:g[(GamepadButton)b]; }
    public static bool Down(Act a){ var k=K(a); var p=P(a); return (k!=null&&k.wasPressedThisFrame)||(p!=null&&p.wasPressedThisFrame); }
    public static bool Held(Act a){ var k=K(a); var p=P(a); return (k!=null&&k.isPressed)||(p!=null&&p.isPressed); }
    public static bool KeyHeld(Act a){ var k=K(a); return k!=null&&k.isPressed; }
    public static bool KeyDown(Act a){ var k=K(a); return k!=null&&k.wasPressedThisFrame; }
    /// Keyboard movement: x = right, y = forward. Arrow keys always work too.
    public static Vector2 Move(){ var k=Keyboard.current; var v=Vector2.zero; if(k==null) return v; if(KeyHeld(Act.Forward)||k.upArrowKey.isPressed) v.y+=1; if(KeyHeld(Act.Back)||k.downArrowKey.isPressed) v.y-=1; if(KeyHeld(Act.Right)||k.rightArrowKey.isPressed) v.x+=1; if(KeyHeld(Act.Left)||k.leftArrowKey.isPressed) v.x-=1; return v; }
    public static string KeyName(Key k){ if(k==Key.None) return "—"; var kb=Keyboard.current; string s=kb!=null?kb[k].displayName:k.ToString(); return k switch{ Key.Space=>"Space",Key.LeftShift=>"Shift",Key.RightShift=>"R Shift",Key.LeftCtrl=>"Ctrl",Key.RightCtrl=>"R Ctrl",Key.LeftAlt=>"Alt",Key.Tab=>"Tab",Key.Enter=>"Enter",Key.Backspace=>"Backspace",_=>string.IsNullOrEmpty(s)?k.ToString():s.ToUpperInvariant() }; }
    public static string PadName(int b)=>b<0?"—":(GamepadButton)b switch{ GamepadButton.South=>"A / Cross",GamepadButton.East=>"B / Circle",GamepadButton.West=>"X / Square",GamepadButton.North=>"Y / Triangle",GamepadButton.LeftShoulder=>"LB",GamepadButton.RightShoulder=>"RB",GamepadButton.LeftTrigger=>"LT",GamepadButton.RightTrigger=>"RT",GamepadButton.LeftStick=>"L stick",GamepadButton.RightStick=>"R stick",GamepadButton.Start=>"Start",GamepadButton.Select=>"Back / Select",GamepadButton.DpadUp=>"D-pad up",GamepadButton.DpadDown=>"D-pad down",GamepadButton.DpadLeft=>"D-pad left",GamepadButton.DpadRight=>"D-pad right",_=>((GamepadButton)b).ToString() };
    /// What to show in a prompt for this action, for whichever device was used last.
    public static string Label(Act a){ bool pad=Gamepad.current!=null&&LastWasPad; return pad&&PadOf(a)>=0?PadName(PadOf(a)):KeyName(KeyOf(a)); }
    public static bool LastWasPad; static double lastPad,lastKey;
    public static void Track(){ var g=Gamepad.current; var k=Keyboard.current; var m=Mouse.current; double t=Time.unscaledTimeAsDouble;
        if(g!=null&&(g.wasUpdatedThisFrame&&(g.leftStick.ReadValue().sqrMagnitude>.1f||g.rightStick.ReadValue().sqrMagnitude>.1f||AnyPad(g)))) lastPad=t;
        if((k!=null&&k.anyKey.isPressed)||(m!=null&&m.delta.ReadValue().sqrMagnitude>4)) lastKey=t; LastWasPad=lastPad>lastKey; }
    static bool AnyPad(Gamepad g){ foreach(GamepadButton b in Enum.GetValues(typeof(GamepadButton))) if(g[b].isPressed) return true; return false; }
    /// The key or button pressed this frame, for rebinding.
    public static Key PressedKey(){ var k=Keyboard.current; if(k==null) return Key.None; foreach(var c in k.allKeys) if(c!=null&&c.wasPressedThisFrame) return c.keyCode; return Key.None; }
    public static int PressedPad(){ var g=Gamepad.current; if(g==null) return None; foreach(GamepadButton b in Enum.GetValues(typeof(GamepadButton))) if(g[b].wasPressedThisFrame&&b!=GamepadButton.Start) return (int)b; return None; }
    public static bool InvertY{ get=>PlayerPrefs.GetInt("invertY",0)==1; set=>PlayerPrefs.SetInt("invertY",value?1:0); }
    public static float Fov{ get=>PlayerPrefs.GetFloat("fov",68); set=>PlayerPrefs.SetFloat("fov",value); }
}
