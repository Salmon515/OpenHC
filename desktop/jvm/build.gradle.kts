import org.jetbrains.kotlin.gradle.dsl.JvmTarget

// 桌面版的协议核心：把仓库里纯 Kotlin 的 core 模块和输入换算逻辑编成一个 fat jar，
// 再由 C# 工程用 IKVM 转成 .NET 程序集给 WinUI 3 调用。协议代码本身一行不改。
//
// 单独一个 Gradle 工程（不放进根 settings.gradle.kts）是为了构建桌面版时不用装 Android SDK。
// 用法见 desktop/README.md：根目录的 gradlew -p desktop/jvm fatJar。
plugins {
    kotlin("jvm") version "2.1.20"
    kotlin("plugin.serialization") version "2.1.20"
}

dependencies {
    implementation("org.jetbrains.kotlinx:kotlinx-serialization-json:1.8.1")
    implementation("org.bouncycastle:bcprov-jdk18on:1.79")
}

// IKVM 8.x 对 Java 8 字节码支持最好；桌面版不需要 Android 6 的 API 约束。
kotlin {
    compilerOptions {
        jvmTarget.set(JvmTarget.JVM_1_8)
    }
}

java {
    sourceCompatibility = JavaVersion.VERSION_1_8
    targetCompatibility = JavaVersion.VERSION_1_8
}

// 输入换算的两个文件不依赖安卓，但同目录下其它文件依赖；编译前单独复制出来。
val inputSources by tasks.registering(Copy::class) {
    from("../../platform/src/main/kotlin/io/github/gcbond/openhc/platform/media") {
        include("TouchMapper.kt", "VideoViewport.kt")
    }
    into(layout.buildDirectory.dir("generated/input-sources"))
}

sourceSets {
    main {
        kotlin.srcDirs(
            // 协议核心：与安卓版同一份源码。
            file("../../core/common/src/main/kotlin"),
            file("../../core/nearby/src/main/kotlin"),
            file("../../core/auth/src/main/kotlin"),
            file("../../core/dmsdp/src/main/kotlin"),
            file("../../core/hisight/src/main/kotlin"),
            file("../../core/session/src/main/kotlin"),
            // 桌面桥接层。
            file("src/main/kotlin"),
        )
        kotlin.srcDir(inputSources)
    }
}

tasks.named("compileKotlin") {
    dependsOn(inputSources)
}

val fatJar by tasks.registering(Jar::class) {
    group = "build"
    description = "把协议核心、依赖和桌面桥接层打成一个给 IKVM 用的 jar"
    archiveBaseName.set("openhc-desktop-core")
    archiveVersion.set("")
    duplicatesStrategy = DuplicatesStrategy.EXCLUDE
    manifest {
        attributes["Implementation-Title"] = "OpenHC Desktop Core"
        attributes["Implementation-Version"] = "0.1.0"
    }
    from(sourceSets.main.get().output)
    dependsOn(configurations.runtimeClasspath)
    from({
        configurations.runtimeClasspath.get()
            .filter { it.name.endsWith(".jar") }
            .map { zipTree(it) }
    })
    exclude("META-INF/*.SF", "META-INF/*.RSA", "META-INF/*.DSA", "META-INF/versions/**", "module-info.class")
}

tasks.named("build") {
    dependsOn(fatJar)
}
