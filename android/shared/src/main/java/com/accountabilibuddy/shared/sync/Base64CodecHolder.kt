package com.accountabilibuddy.shared.sync

/**
 * Holds the [Base64Codec] the platform installed. There is no default: asking for it before [install] throws, so a missing
 * install is found at once and never answered with a different encoding.
 */
object Base64CodecHolder {
    @Volatile
    private var installed: Base64Codec? = null

    /** The installed codec. @throws IllegalStateException Nothing was installed yet. */
    val codec: Base64Codec
        get() = installed ?: throw IllegalStateException(
            "No Base64Codec is installed: the app must call Base64CodecHolder.install before using SyncKey or PinnedTrustManager."
        )

    /** Installs [codec] for the whole process (call it again to replace it). */
    fun install(codec: Base64Codec) {
        installed = codec
    }
}
