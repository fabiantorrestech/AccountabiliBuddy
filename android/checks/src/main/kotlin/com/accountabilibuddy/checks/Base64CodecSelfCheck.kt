package com.accountabilibuddy.checks

import com.accountabilibuddy.shared.sync.Base64CodecHolder
import com.accountabilibuddy.shared.sync.SyncKeyCode

/**
 * Cleanup A0.2: :shared reaches Base64 only through the installed [com.accountabilibuddy.shared.sync.Base64Codec]. The expected
 * strings were taken from the checks' old android.util.Base64 stand-in (java.util.Base64 URL encoder without padding) before the
 * change, so the codec's bytes did not move: lengths around the 57 / 76 byte line breaks of MIME-style wrapping included.
 */
object Base64CodecSelfCheck {
    private fun sample(length: Int): ByteArray = ByteArray(length) { ((it * 37 + 11) and 0xFF).toByte() }

    private val expected = mapOf(
        0 to "",
        1 to "Cw",
        2 to "CzA",
        3 to "CzBV",
        57 to "CzBVep_E6Q4zWH2ix-wRNluApcrvFDleg6jN8hc8YYar0PUaP2SJrtP4HUJnjLHW-yBFao-02f4j",
        58 to "CzBVep_E6Q4zWH2ix-wRNluApcrvFDleg6jN8hc8YYar0PUaP2SJrtP4HUJnjLHW-yBFao-02f4jSA",
        76 to "CzBVep_E6Q4zWH2ix-wRNluApcrvFDleg6jN8hc8YYar0PUaP2SJrtP4HUJnjLHW-yBFao-02f4jSG2St9wBJktwlbrfBClOc5i94g",
        77 to "CzBVep_E6Q4zWH2ix-wRNluApcrvFDleg6jN8hc8YYar0PUaP2SJrtP4HUJnjLHW-yBFao-02f4jSG2St9wBJktwlbrfBClOc5i94gc",
        200 to "CzBVep_E6Q4zWH2ix-wRNluApcrvFDleg6jN8hc8YYar0PUaP2SJrtP4HUJnjLHW-yBFao-02f4jSG2St9wBJktwlbrfBClOc5i94gcsUXabwOUKL1R5nsPoDTJXfKHG6xA1Wn-kye4TOF2Cp8zxFjtgharP9Bk-Y4it0vccQWaLsNX6H0RpjrPY_SJHbJG22wAlSm-Uud4DKE1yl7zhBitQdZq_5AkuU3idwucMMVZ7oMXqDzRZfqPI7RI3XIGmy_AVOl-Eqc4",
    )

    fun run(report: CheckReport) {
        val codec = Base64CodecHolder.codec
        for ((length, text) in expected) {
            val bytes = sample(length)
            val encoded = codec.encodeUrlSafeNoPadding(bytes)
            report.check("base64-codec: $length bytes encode to the old stand-in's text", encoded == text, encoded)
            report.check(
                "base64-codec: $length bytes decode back",
                java.util.Base64.getUrlDecoder().decode(encoded).contentEquals(bytes),
            )
        }

        // Bytes that hit the two characters that differ from standard base64 ("+" is "-", "/" is "_"): the old stand-in gave "----_____g".
        val alphabet = byteArrayOf(0xFB.toByte(), 0xEF.toByte(), 0xBE.toByte(), 0xFF.toByte(), 0xFF.toByte(), 0xFF.toByte(), 0xFE.toByte())
        report.check("base64-codec: the URL-safe alphabet, no padding", codec.encodeUrlSafeNoPadding(alphabet) == "----_____g", codec.encodeUrlSafeNoPadding(alphabet))

        // SyncKey's relay token goes through the holder: 32 bytes are 43 characters, no padding, no line break.
        val token = SyncKeyCode.parse("0123456789ABCDEFGHJKMNPQRSTVWXYZ01234567")?.relayTokenFor("pin")
        report.check("base64-codec: a relay token is 43 base64url characters", token != null && token.length == 43 && token.all { it.isLetterOrDigit() || it == '-' || it == '_' }, "$token")

        // With nothing installed the holder throws (no silent fallback); put the codec back afterwards.
        val field = Base64CodecHolder::class.java.getDeclaredField("installed").apply { isAccessible = true }
        val installed = field.get(Base64CodecHolder)
        field.set(Base64CodecHolder, null)
        val threw = try {
            Base64CodecHolder.codec
            false
        } catch (e: IllegalStateException) {
            true
        } finally {
            field.set(Base64CodecHolder, installed)
        }
        report.check("base64-codec: nothing installed throws IllegalStateException", threw)
        report.check("base64-codec: the codec is back after that check", Base64CodecHolder.codec === codec)
    }
}
