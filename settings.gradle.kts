pluginManagement {
    repositories {
        mavenCentral()
        gradlePluginPortal()
    }
}

dependencyResolutionManagement {
    repositoriesMode.set(RepositoriesMode.FAIL_ON_PROJECT_REPOS)
    repositories {
        mavenCentral()
    }
}

rootProject.name = "openhc"

// 协议核心：纯 Kotlin/JVM，与 Windows 桌面版共用。按协议分层拆模块。
include(":core:common")
include(":core:nearby")
include(":core:auth")
include(":core:dmsdp")
include(":core:hisight")
// 会话编排：把上面几层串成一次完整连接，并提供基于 java.net 的阻塞 I/O 执行器（纯 JVM）。
include(":core:session")

// 桌面调试工具：在电脑的 JVM 上直接连真手机跑完整会话（不打进安装包）。
include(":tools:desktop")
