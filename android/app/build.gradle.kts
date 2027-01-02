plugins {
    alias(libs.plugins.android.application)
    alias(libs.plugins.kotlin.compose)
}

android {
    namespace = "com.fcglitches.vlcredesign"
    compileSdk {
        version = release(37)
    }

    defaultConfig {
        applicationId = "com.fcglitches.vlcredesign"
        minSdk = 26
        targetSdk = 37
        // The update test builds a second, newer app: -PappCode=99 -PappVersion=9.9.9, both looking at a server of its own.
        versionCode = (findProperty("appCode") as String?)?.toInt() ?: 6
        versionName = findProperty("appVersion") as String? ?: "0.5.1"
        buildConfigField("String", "SITE", "\"${findProperty("site") ?: "https://vlc.youssefbenaida.com"}\"")
        buildConfigField("String", "UPDATES", "\"${findProperty("updates") ?: "https://api.github.com/repos/FCGLITCHES/vlc-redesigned/releases/latest"}\"")
        testInstrumentationRunner = "androidx.test.runner.AndroidJUnitRunner"
    }

    buildTypes {
        release {
            // Signed with the debug key so the APK installs directly for testing (sideloading).
            signingConfig = signingConfigs.getByName("debug")
            optimization {
                enable = false
            }
        }
    }
    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
    buildFeatures {
        compose = true
        buildConfig = true
    }
}

dependencies {
    implementation(platform(libs.androidx.compose.bom))
    implementation(libs.androidx.activity.compose)
    implementation(libs.androidx.compose.material3)
    implementation(libs.androidx.compose.material.icons.extended)
    implementation(libs.androidx.compose.ui)
    implementation(libs.androidx.compose.ui.graphics)
    implementation(libs.androidx.compose.ui.tooling.preview)
    implementation(libs.androidx.core.ktx)
    implementation(libs.androidx.lifecycle.runtime.compose)
    implementation(libs.androidx.lifecycle.viewmodel.compose)
    implementation(libs.androidx.media3.exoplayer)
    implementation(libs.androidx.media3.session)
    implementation(libs.androidx.media3.ui)
    implementation(libs.androidx.media3.hls)
    implementation(libs.androidx.media3.dash)
    debugImplementation(libs.androidx.compose.ui.tooling)
    androidTestImplementation(libs.androidx.test.junit)
    androidTestImplementation(libs.androidx.test.runner)
    androidTestImplementation(libs.androidx.test.uiautomator)
}
