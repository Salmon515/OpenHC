import org.jetbrains.kotlin.gradle.dsl.JvmTarget
import org.jetbrains.kotlin.gradle.dsl.KotlinJvmProjectExtension

plugins {
    alias(libs.plugins.kotlin.jvm) apply false
}

val catalog = libs

subprojects {
    // 纯 JVM 模块（协议核心）：产出 Java 11 字节码，测试用 JUnit 4。
    plugins.withId("org.jetbrains.kotlin.jvm") {
        extensions.configure<JavaPluginExtension> {
            sourceCompatibility = JavaVersion.VERSION_11
            targetCompatibility = JavaVersion.VERSION_11
        }
        extensions.configure<KotlinJvmProjectExtension> {
            compilerOptions.jvmTarget.set(JvmTarget.JVM_11)
        }
        tasks.withType<Test>().configureEach { useJUnit() }
        dependencies { "testImplementation"(catalog.kotlin.test) }
    }
}
