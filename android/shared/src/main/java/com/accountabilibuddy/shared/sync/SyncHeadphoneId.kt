package com.accountabilibuddy.shared.sync

import java.util.Locale
import javax.crypto.Mac
import javax.crypto.spec.SecretKeySpec

/**
 * The id of a pair of Bluetooth headphones in a sync file (ADR 96), as on the PC (Core's SyncHeadphoneId): the same headphones give
 * the same id on every device of the group, and nothing outside the group can turn it back into the address or match it across groups.
 *
 * Derivation: `labelKey = HMAC-SHA256(groupKey, UTF-8 "ab.headphone.v1")`, then
 * `id = lower-case hex of the first 16 bytes of HMAC-SHA256(labelKey, UTF-8 address)`, where the group key is the sync key's
 * 32-byte AES key ([SyncKey.key]) and the address is written "AA:BB:CC:DD:EE:FF" (upper case, colons). Pure.
 */
object SyncHeadphoneId {
    private const val LABEL = "ab.headphone.v1"
    private const val ID_BYTES = 16
    private const val HMAC = "HmacSHA256"
    private const val HEX_DIGITS = "0123456789abcdef"

    /** The id for the headphones at [address] in the group whose AES key is [groupKey]; null when [address] isn't a usable address. */
    fun of(groupKey: ByteArray, address: String): String? {
        val normalized = normalize(address) ?: return null
        val labelKey = hmac(groupKey, LABEL.toByteArray(Charsets.UTF_8))
        try {
            val full = hmac(labelKey, normalized.toByteArray(Charsets.UTF_8))
            return toHex(full.copyOf(ID_BYTES))
        } finally {
            labelKey.fill(0)
        }
    }

    /**
     * The address as "AA:BB:CC:DD:EE:FF" from any case with colons or dashes; null for anything else, such as the
     * "XX:XX:XX:XX:EE:FF" Android gives an app without Bluetooth permission, or all zeros.
     */
    fun normalize(address: String): String? {
        val hex = address.trim().filterNot { it == ':' || it == '-' }
        if (hex.length != 12 || !hex.all { it in '0'..'9' || it in 'a'..'f' || it in 'A'..'F' }) {
            return null
        }

        val upper = hex.uppercase(Locale.ROOT)
        if (upper.all { it == '0' }) {
            return null
        }

        return upper.chunked(2).joinToString(":")
    }

    private fun hmac(key: ByteArray, message: ByteArray): ByteArray {
        val mac = Mac.getInstance(HMAC)
        mac.init(SecretKeySpec(key, HMAC))
        return mac.doFinal(message)
    }

    private fun toHex(bytes: ByteArray): String = buildString(bytes.size * 2) {
        for (value in bytes) {
            append(HEX_DIGITS[(value.toInt() shr 4) and 0x0F])
            append(HEX_DIGITS[value.toInt() and 0x0F])
        }
    }
}
