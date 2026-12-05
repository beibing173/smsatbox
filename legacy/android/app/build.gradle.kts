// ============================================================================
//  SMSATBOX · Android App 模块构建脚本
//
//  版本号来源优先级：
//    1. version.properties（CI 会写）
//    2. 从 buildconfig 或环境变量推断
//    3. 默认值
//
//  ⚠ versionCode 必须递增，否则 Android 拒绝覆盖安装。
//    这里从版本名自动计算，保证每次发版都在增长。
// ============================================================================
import java.util.Properties

plugins {
    id("com.android.application")
    id("org.jetbrains.kotlin.android")
}

// 读取版本号：与全平台保持一致
val versionProps = Properties().apply {
    val f = rootProject.file("version.properties")
    if (f.exists()) f.inputStream().use { load(it) }
}

val appVersionName: String = versionProps.getProperty("VERSION_NAME")
    ?: System.getenv("SMSATBOX_ANDROID_VERSION")
    ?: "4.1.0"

// versionCode 从版本名自动算：4.1.0 → 40100
//   规则：major * 10000 + minor * 100 + patch
//   这样 4.1.0 → 40100，4.2.0 → 40200，保证单调递增。
//   如果 version.properties 里显式给了 VERSION_CODE，优先用它（允许手动跳号）。
val appVersionCode: Int = versionProps.getProperty("VERSION_CODE")?.toIntOrNull()
    ?: run {
        val nums = appVersionName.split(".").mapNotNull { it.toIntOrNull() }
        when (nums.size) {
            3 -> nums[0] * 10000 + nums[1] * 100 + nums[2]
            2 -> nums[0] * 10000 + nums[1] * 100
            1 -> nums[0] * 10000
            else -> 40100
        }
    }


android {
    namespace = "com.smsatbox.app"
    compileSdk = 34

    defaultConfig {
        applicationId = "com.smsatbox.app"
        // 兼容 Android 7.0 (API 24) 及以上。
        // 注：鸿蒙 4.2 底层是 Android 11/12（API 30/31），远高于此，完全支持。
        minSdk = 24
        targetSdk = 34
        versionCode = appVersionCode
        versionName = appVersionName

        // 内嵌 GitHub 仓库坐标，供独立升级使用（绝不经过 Server）
        buildConfigField("String", "GITHUB_OWNER", "\"beibing173\"")
        buildConfigField("String", "GITHUB_REPO", "\"smsatbox\"")
        buildConfigField("String", "APP_VERSION", "\"$appVersionName\"")
    }

    buildFeatures {
        buildConfig = true
        viewBinding = true
    }

    signingConfigs {
        create("release") {
            // CI 会把 keystore 从 Secrets 解码到 keystore/smsatbox.jks
            // 本地无此文件时回退到 debug 签名
            val ksFile = rootProject.file("keystore/smsatbox.jks")
            if (ksFile.exists()) {
                storeFile = ksFile

                // 密码必须从环境变量读，不提供任何默认值。
                // 早期版本这里写了 ?: "smsatbox" 兜底，导致密码进了公开仓库，
                // 密钥等同于公开，只能整体废弃换新。
                val storePw = System.getenv("KEYSTORE_PASSWORD")
                val keyPw = System.getenv("KEY_PASSWORD")
                // 别名也不该有默认值 —— 虽然别名不是密码，但硬编码会让密钥轮换时出错。
                // 缺失就报错，逼着 CI 配置完整。
                val alias = System.getenv("KEY_ALIAS")
                    ?: throw GradleException(
                        "缺少 KEY_ALIAS 环境变量。请设置签名密钥的别名。"
                    )

                if (storePw.isNullOrBlank() || keyPw.isNullOrBlank()) {
                    throw GradleException(
                        "缺少签名密码环境变量。请设置 KEYSTORE_PASSWORD / KEY_PASSWORD，" +
                        "或删除 keystore/smsatbox.jks 改用 debug 签名。"
                    )
                }

                storePassword = storePw
                keyAlias = alias
                keyPassword = keyPw
            }
        }
    }

    buildTypes {
        release {
            isMinifyEnabled = false
            proguardFiles(
                getDefaultProguardFile("proguard-android-optimize.txt"),
                "proguard-rules.pro"
            )

            // 必须使用正式密钥。
            //
            // 以前这里是「没密钥就退回 debug 签名」，这很危险 ——
            // debug 签名的证书和 release 不同，装出去用户升级时会报
            // 「签名不一致，无法安装」，只能卸载重装。
            //
            // 现在没密钥直接构建失败，宁可不出包也不出签错的包。
            val releaseKs = rootProject.file("keystore/smsatbox.jks")
            if (!releaseKs.exists()) {
                throw GradleException(
                    "找不到签名密钥 keystore/smsatbox.jks。\n" +
                    "正式包必须用固定密钥签名，否则用户无法覆盖升级。\n" +
                    "本地调试请用 assembleDebug，不要构建 release。"
                )
            }
            signingConfig = signingConfigs.getByName("release")
        }
        debug {
            applicationIdSuffix = ".debug"
            versionNameSuffix = "-debug"
        }
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
    kotlinOptions {
        jvmTarget = "17"
    }
    packaging {
        resources.excludes += setOf("/META-INF/{AL2.0,LGPL2.1}")
    }
}

dependencies {
    implementation("androidx.core:core-ktx:1.13.1")
    implementation("androidx.appcompat:appcompat:1.7.0")
    implementation("com.google.android.material:material:1.12.0")
    implementation("androidx.constraintlayout:constraintlayout:2.1.4")
    implementation("androidx.recyclerview:recyclerview:1.3.2")
    implementation("androidx.swiperefreshlayout:swiperefreshlayout:1.1.0")
    implementation("androidx.lifecycle:lifecycle-runtime-ktx:2.8.4")
    implementation("org.jetbrains.kotlinx:kotlinx-coroutines-android:1.8.1")
    implementation("com.squareup.okhttp3:okhttp:4.12.0")
    implementation("org.json:json:20240303")

    testImplementation("junit:junit:4.13.2")
}
