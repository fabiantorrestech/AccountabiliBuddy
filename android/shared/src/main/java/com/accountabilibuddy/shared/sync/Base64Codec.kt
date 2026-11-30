package com.accountabilibuddy.shared.sync

/**
 * The one Base64 operation :shared needs from the platform, so :shared stays pure Kotlin (no android.* import): the phone's
 * implementation answers with android.util.Base64, the scratch checks' with java.util.Base64. Installed once at process start
 * through [Base64CodecHolder].
 */
interface Base64Codec {
    /**
     * [input] as base64url text: the URL-safe alphabet ("-" and "_"), no "=" padding and no line wrapping (on Android:
     * Base64.URL_SAFE or Base64.NO_PADDING or Base64.NO_WRAP). Used for the relay's bearer token and a certificate's pin.
     */
    fun encodeUrlSafeNoPadding(input: ByteArray): String
}
