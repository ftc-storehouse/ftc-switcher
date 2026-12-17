# Keep Kotlinx Serialization generated serializers
-keepattributes *Annotation*, InnerClasses
-dontnote kotlinx.serialization.AnnotationsKt

-keepclassmembers class kotlinx.serialization.json.** {
    *** Companion;
}
-keepclasseswithmembers class kotlinx.serialization.json.** {
    kotlinx.serialization.KSerializer serializer(...);
}
-keep,includedescriptorclasses class com.ftcswitcher.remote.data.**$$serializer { *; }
-keepclassmembers class com.ftcswitcher.remote.data.** {
    *** Companion;
}
-keepclasseswithmembers class com.ftcswitcher.remote.data.** {
    kotlinx.serialization.KSerializer serializer(...);
}

# OkHttp & ZXing
-dontwarn okhttp3.**
-dontwarn okio.**
-dontwarn com.google.zxing.**
-dontwarn com.journeyapps.barcodescanner.**
-keep class com.ftcswitcher.remote.ui.QrCaptureActivity { *; }
-keep class com.ftcswitcher.remote.service.ApprovalActionReceiver { *; }
-keep class com.ftcswitcher.remote.service.RemoteKeepAliveService { *; }
