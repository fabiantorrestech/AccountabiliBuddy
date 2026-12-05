// Round 2 parity checks (plan §3b item 9): a plain JVM program, not part of any app. It compiles selected pure files of
// :shared by source path and runs them against JSON fixtures the C# checks write (the PC's inputs and outputs), printing
// PASS/FAIL. Run: ./gradlew :checks:run (fixtures from <repo>/fixtures/parity, or --args="--fixtures <dir>"; --args="--self-only" runs the Kotlin self-checks alone).
// Nothing new is downloaded: Kotlin's JVM plugin comes from the Kotlin Gradle plugin already on the build classpath (AGP's
// built-in Kotlin and the Compose plugin), `application` is Gradle's own, and kotlinx.serialization.json is :shared's own.
plugins {
    kotlin("jvm")
    application
}

// Only pure files (no Android API) of :shared, listed one by one; add a file here when a check needs it. :shared itself is
// an Android library, so a JVM project can't depend on it.
val sharedSources = listOf(
    "com/accountabilibuddy/shared/sync/TaskPlannedFor.kt",
    "com/accountabilibuddy/shared/sync/TaskStepLetters.kt",
    "com/accountabilibuddy/shared/sync/TaskLabels.kt",
    // Round 2 R4.7: the goals model and maths (every file of the package is pure Kotlin + kotlinx.serialization.json).
    "com/accountabilibuddy/shared/goals/*.kt",
    // Round 2 R7.1: the task model, its field merge and the old task fields, with the sync file's JSON for the old fields: every
    // pure file of :shared's root and sync packages (sharedExcluded lists the ones that need Android).
    "com/accountabilibuddy/shared/tasks/*.kt",
    "com/accountabilibuddy/shared/sync/*.kt",
    "com/accountabilibuddy/shared/*.kt",
    // PS1b (ADR 85): the phone session engine and its rules (shared/session; sync/ already holds GroupSessions and SessionPieces).
    "com/accountabilibuddy/shared/session/*.kt",
)

// Files of the packages above that are not compiled here (PinnedTrustManager and the Rekey files). :shared has no Android import any
// more (TokenVault lives in :app). SyncKey and SyncFileCodec are compiled (GS4 review): SyncKey's relay token goes through the
// Base64Codec that main() installs (Base64Codec checks, JvmBase64Codec), so the phone's history codec opens the PC's sealed files here.
val sharedExcluded = listOf(
    "com/accountabilibuddy/shared/sync/PinnedTrustManager.kt",
    "com/accountabilibuddy/shared/sync/RekeyBuilder.kt",
    "com/accountabilibuddy/shared/sync/RekeyCodec.kt",
    "com/accountabilibuddy/shared/sync/RekeyWrap.kt",
)

java {
    sourceCompatibility = JavaVersion.VERSION_17
    targetCompatibility = JavaVersion.VERSION_17
}

// The listed files are copied into build/sharedSrc and compiled from there, so :shared's source folder is never a second content
// root of this module (Android Studio flags "duplicate content roots" otherwise).
val sharedCopy = tasks.register<Sync>("copySharedSources") {
    from("../shared/src/main/java") {
        include(sharedSources)
        exclude(sharedExcluded)
    }
    // PH1 + TD1: the phone's pure Today rules (the layout parts, hide-all validity, the one-time steps card) live in :app but use no
    // Android API; they are compiled here by path too.
    from("../app/src/main/java") {
        include(
            "com/accountabilibuddy/companion/today/TodayItem.kt",
            "com/accountabilibuddy/companion/today/TodayLayout.kt",
            "com/accountabilibuddy/companion/today/TodayPlacement.kt",
            "com/accountabilibuddy/companion/today/StepsMovedRules.kt",
            // PT1: the Options sheet's words (the Group by pills); pure.
            "com/accountabilibuddy/companion/ui/tasks/page/TaskViewWords.kt",
            // GS4 review: the phone's history codec (no Android API) opens the PC's sealed ABM1 / ABY1 files; the weekly environment's
            // fail-safe default and the wiring decisions are pure too.
            "com/accountabilibuddy/companion/goals/PhoneGoalHistoryCodec.kt",
            "com/accountabilibuddy/companion/goals/PhoneWeeklyEnvironment.kt",
            "com/accountabilibuddy/companion/goals/PhoneGoalSyncWiring.kt",
            // SYNC1c: what the phone keeps of a received file (pure: the re-read check runs a second pass over it).
            "com/accountabilibuddy/companion/sync/SyncCarry.kt",
            "com/accountabilibuddy/companion/sync/ReceivedDevice.kt",
            // FX-A (Q880): the phone's backup file writes clean text (no internal time marks); the file and what it needs are pure.
            "com/accountabilibuddy/companion/data/BackupFile.kt",
            "com/accountabilibuddy/companion/data/JsonValues.kt",
            "com/accountabilibuddy/companion/data/ImportException.kt",
            // FX-A: the editor's unsaved-changes rule, the sheets' refusal rule, the reminders' ids and the 12-hour clock are pure too.
            "com/accountabilibuddy/companion/ui/goals/GoalEditorDirty.kt",
            "com/accountabilibuddy/companion/ui/sheets/SheetDiscardRules.kt",
            "com/accountabilibuddy/companion/notify/GoalReminderIds.kt",
            "com/accountabilibuddy/companion/engine/ClockFormat.kt",
            "com/accountabilibuddy/companion/ui/tasks/page/AddTaskDirty.kt",
            // PS1b (B9/B10): the phone's counted-focus union and what it needs (FocusWindows takes the trusted now: a phone's stamp ahead of it
            // ends its open piece at now). (engine/DayTimeline.kt's unused CategoryBehavior import was dropped so DayPlan.kt isn't needed.)
            "com/accountabilibuddy/companion/stats/FocusWindows.kt",
            "com/accountabilibuddy/companion/stats/StatsDay.kt",
            "com/accountabilibuddy/companion/engine/DayTimeline.kt",
            "com/accountabilibuddy/companion/model/LocalWindow.kt",
            // PS2a (ADR 85): the phone session's store (File + a handed-in sealer), ports and controller: pure Kotlin, driven here with fakes.
            "com/accountabilibuddy/companion/session/PhoneSessionController.kt",
            "com/accountabilibuddy/companion/session/PhoneSessionPorts.kt",
            "com/accountabilibuddy/companion/session/PhoneSessionSealer.kt",
            "com/accountabilibuddy/companion/session/PhoneSessionStart.kt",
            "com/accountabilibuddy/companion/session/PhoneSessionStore.kt",
            // PS2b: this phone's own sessions as a device (counting), and the write gate that keeps the file rewritten every 2 minutes during a session.
            "com/accountabilibuddy/companion/session/PhoneSessionFiles.kt",
            "com/accountabilibuddy/companion/session/PhoneSessionBoundedWait.kt",
            "com/accountabilibuddy/companion/sync/OwnFileWriteGate.kt",
            // lmp-lock (ADR 73-75): the pure rules of the phone LockMyPhone-Extended lock (checked by LmpLockSelfCheck).
            "com/accountabilibuddy/companion/essentials/LooserChangeRules.kt",
            "com/accountabilibuddy/companion/essentials/HoldRules.kt",
            "com/accountabilibuddy/companion/essentials/CapabilityMemory.kt",
            "com/accountabilibuddy/companion/essentials/RedirectRules.kt",
            "com/accountabilibuddy/companion/essentials/SigningCertificates.kt",
            // A5: when the Essentials return watch brings the screen back (checked by EssentialsReturnSelfCheck).
            "com/accountabilibuddy/companion/essentials/EssentialsReturnRules.kt",
            // PS2c: the mode switch's and the pause's waiting rules (a pending switch or pause does not apply while a phone session runs).
            "com/accountabilibuddy/companion/guidance/GuidanceRules.kt",
            "com/accountabilibuddy/companion/pause/PauseRules.kt",
            // CP1a: the default device name (the debug build adds " (debug)").
            "com/accountabilibuddy/companion/sync/DefaultDeviceName.kt",
            // ADR 92: which apps answer a play or pause for their noise player.
            "com/accountabilibuddy/companion/sync/NoiseVersions.kt",
        )
    }
    into(layout.buildDirectory.dir("sharedSrc"))
}

kotlin {
    compilerOptions {
        jvmTarget.set(org.jetbrains.kotlin.gradle.dsl.JvmTarget.JVM_17)
    }
    sourceSets.named("main") {
        kotlin.srcDir(sharedCopy)
    }
}

dependencies {
    implementation(libs.kotlinx.serialization.json)
}

// The JVM plugin adds Kotlin's scripting compiler plugin (for .kts sources) by default; this module has no scripts, and the
// artifact isn't otherwise part of the build, so it is left out rather than downloaded.
configurations.matching { it.name.startsWith("kotlinCompilerPluginClasspath") }.configureEach {
    exclude(group = "org.jetbrains.kotlin", module = "kotlin-scripting-compiler-embeddable")
}

application {
    mainClass.set("com.accountabilibuddy.checks.MainKt")
}

// The repo root (android/ sits directly under it), so the default fixture folder <root>/fixtures/parity doesn't depend on the working directory.
tasks.named<JavaExec>("run") {
    systemProperty("checks.repoRoot", rootProject.projectDir.parentFile.absolutePath)
}
