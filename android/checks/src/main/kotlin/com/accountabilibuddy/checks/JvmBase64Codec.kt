package com.accountabilibuddy.checks

import com.accountabilibuddy.shared.sync.Base64Codec

/**
 * The checks' [Base64Codec] on a plain JVM: the URL-safe alphabet, no padding, no wrapping, which is what the phone's
 * android.util.Base64 gives with URL_SAFE or NO_PADDING or NO_WRAP. Same output as the checks' old android.util.Base64 stand-in.
 */
object JvmBase64Codec : Base64Codec {
    override fun encodeUrlSafeNoPadding(input: ByteArray): String = java.util.Base64.getUrlEncoder().withoutPadding().encodeToString(input)
}
