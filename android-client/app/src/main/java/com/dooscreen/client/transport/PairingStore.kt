package com.dooscreen.client.transport

import android.content.Context
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import java.security.KeyStore
import java.security.SecureRandom
import java.util.Base64
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec

/**
 * Stores paired Windows Host keys wrapped by an Android Keystore AES-256-GCM master key.
 * Zero plaintext keys touch disk, zero third-party libraries, and zero writes happen while streaming.
 */
class PairingStore(context: Context) {
    private val prefs = context.getSharedPreferences("dooscreen_pairing", Context.MODE_PRIVATE)
    private val keyAlias = "dooscreen_pairing_master_v1"

    val clientId: String
        get() {
            val existing = prefs.getString("client_id", null)
            if (!existing.isNullOrBlank()) return existing
            val bytes = ByteArray(16)
            SecureRandom().nextBytes(bytes)
            val id = bytes.joinToString("") { "%02x".format(it) }
            prefs.edit().putString("client_id", id).apply()
            return id
        }

    val pairedHostCount: Int
        get() = prefs.all.keys.count { it.startsWith("host_ct_") }

    fun getHostKey(hostId: String): ByteArray? {
        if (hostId.isBlank()) return null
        val ivB64 = prefs.getString("host_iv_$hostId", null) ?: return null
        val ctB64 = prefs.getString("host_ct_$hostId", null) ?: return null
        return try {
            val iv = Base64.getDecoder().decode(ivB64)
            val ct = Base64.getDecoder().decode(ctB64)
            val cipher = Cipher.getInstance("AES/GCM/NoPadding")
            cipher.init(Cipher.DECRYPT_MODE, getOrCreateMasterKey(), GCMParameterSpec(128, iv))
            val plain = cipher.doFinal(ct)
            if (plain.size == 32) plain else null
        } catch (_: Exception) {
            null
        }
    }

    fun saveHostKey(hostId: String, hostLabel: String, key32: ByteArray) {
        require(hostId.isNotBlank() && key32.size == 32)
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(Cipher.ENCRYPT_MODE, getOrCreateMasterKey())
        val ct = cipher.doFinal(key32)
        val iv = cipher.iv
        prefs.edit()
            .putString("host_iv_$hostId", Base64.getEncoder().encodeToString(iv))
            .putString("host_ct_$hostId", Base64.getEncoder().encodeToString(ct))
            .putString("host_label_$hostId", hostLabel.take(64))
            .apply()
    }

    fun clearAllHosts() {
        val editor = prefs.edit()
        prefs.all.keys.filter { it.startsWith("host_") }.forEach { editor.remove(it) }
        editor.apply()
    }

    private fun getOrCreateMasterKey(): SecretKey {
        val ks = KeyStore.getInstance("AndroidKeyStore").apply { load(null) }
        val existing = ks.getKey(keyAlias, null) as? SecretKey
        if (existing != null) return existing

        val kg = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore")
        val spec = KeyGenParameterSpec.Builder(
            keyAlias,
            KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT
        )
            .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
            .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
            .setKeySize(256)
            .build()
        kg.init(spec)
        return kg.generateKey()
    }
}
