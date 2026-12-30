# DooScreen Android ProGuard / R8 Rules
-keep class com.dooscreen.client.protocol.** { *; }
-keep class com.dooscreen.client.util.DeviceHardwareCapabilities { *; }
-keep class com.dooscreen.client.transport.SessionEvent { *; }
-keep class com.dooscreen.client.transport.SessionEvent$** { *; }
-dontwarn org.json.**
