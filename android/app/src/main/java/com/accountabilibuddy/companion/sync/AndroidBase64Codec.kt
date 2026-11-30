package com.accountabilibuddy.companion.sync

import android.util.Base64
import com.accountabilibuddy.shared.sync.Base64Codec

/** The phone's [Base64Codec]: android.util.Base64 with the flags :shared's two call sites always used. */
object AndroidBase64Codec : Base64Codec {
    override fun encodeUrlSafeNoPadding(input: ByteArray): String =
        Base64.encodeToString(input, Base64.URL_SAFE or Base64.NO_PADDING or Base64.NO_WRAP)
}
