package com.wifibarcodescanner

import android.Manifest
import android.content.pm.PackageManager
import android.media.AudioManager
import android.media.ToneGenerator
import android.os.Bundle
import android.util.Base64
import android.widget.Button
import android.widget.EditText
import android.widget.TextView
import androidx.appcompat.app.AppCompatActivity
import androidx.camera.core.CameraSelector
import androidx.camera.core.ImageAnalysis
import androidx.camera.core.Preview
import androidx.camera.lifecycle.ProcessCameraProvider
import androidx.core.app.ActivityCompat
import androidx.core.content.ContextCompat
import androidx.camera.view.PreviewView
import com.google.mlkit.vision.barcode.BarcodeScanning
import com.google.mlkit.vision.barcode.common.Barcode
import com.google.mlkit.vision.common.InputImage
import java.net.Socket
import java.nio.charset.StandardCharsets
import java.util.concurrent.Executors
import java.util.concurrent.atomic.AtomicBoolean

class MainActivity : AppCompatActivity() {
    private lateinit var previewView: PreviewView
    private lateinit var statusText: TextView
    private lateinit var lastScan: TextView
    private lateinit var ipInput: EditText
    private lateinit var portInput: EditText
    private lateinit var connectButton: Button
    private val cameraExecutor = Executors.newSingleThreadExecutor()
    private val networkExecutor = Executors.newSingleThreadExecutor()
    private val connecting = AtomicBoolean(false)
    @Volatile private var socket: Socket? = null
    @Volatile private var targetHost = ""
    @Volatile private var targetPort = 5055
    @Volatile private var lastValue = ""
    @Volatile private var lastSentAt = 0L
    private val scanner by lazy { BarcodeScanning.getClient() }
    private val toneGenerator by lazy {
        ToneGenerator(AudioManager.STREAM_NOTIFICATION, 85)
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setContentView(R.layout.activity_main)
        previewView = findViewById(R.id.previewView)
        statusText = findViewById(R.id.statusText)
        lastScan = findViewById(R.id.lastScan)
        ipInput = findViewById(R.id.ipInput)
        portInput = findViewById(R.id.portInput)
        connectButton = findViewById(R.id.connectButton)
        connectButton.setOnClickListener { connectToPc() }
        if (ContextCompat.checkSelfPermission(this, Manifest.permission.CAMERA) == PackageManager.PERMISSION_GRANTED) startCamera()
        else ActivityCompat.requestPermissions(this, arrayOf(Manifest.permission.CAMERA), 100)
    }

    override fun onRequestPermissionsResult(requestCode: Int, permissions: Array<out String>, grantResults: IntArray) {
        super.onRequestPermissionsResult(requestCode, permissions, grantResults)
        if (requestCode == 100 && grantResults.isNotEmpty() && grantResults[0] == PackageManager.PERMISSION_GRANTED) startCamera()
        else statusText.text = "Izin kamera diperlukan untuk pemindaian"
    }

    private fun startCamera() {
        val providerFuture = ProcessCameraProvider.getInstance(this)
        providerFuture.addListener({
            val provider = providerFuture.get()
            val preview = Preview.Builder().build().also { it.setSurfaceProvider(previewView.surfaceProvider) }
            val analysis = ImageAnalysis.Builder().setBackpressureStrategy(ImageAnalysis.STRATEGY_KEEP_ONLY_LATEST).build()
            analysis.setAnalyzer(cameraExecutor) { proxy ->
                val media = proxy.image
                if (media == null) { proxy.close(); return@setAnalyzer }
                val image = InputImage.fromMediaImage(media, proxy.imageInfo.rotationDegrees)
                scanner.process(image)
                    .addOnSuccessListener { codes ->
                        val code = codes.firstOrNull { candidate ->
                            !candidate.rawValue.isNullOrBlank() && isInsideScanLine(candidate, proxy.width, proxy.height, proxy.imageInfo.rotationDegrees)
                        }
                        if (code != null) onBarcode(code)
                    }
                    .addOnCompleteListener { proxy.close() }
            }
            try {
                provider.unbindAll()
                provider.bindToLifecycle(this, CameraSelector.DEFAULT_BACK_CAMERA, preview, analysis)
            } catch (e: Exception) { runOnUiThread { statusText.text = "Kamera gagal dibuka: ${e.message}" } }
        }, ContextCompat.getMainExecutor(this))
    }

    // QR tetap dipindai di seluruh preview. Barcode 1D diperiksa
    // pada sumbu vertikal gambar yang sudah diputar oleh ML Kit.
    private fun isInsideScanLine(code: Barcode, imageWidth: Int, imageHeight: Int, rotationDegrees: Int): Boolean {
        if (code.format == Barcode.FORMAT_QR_CODE) return true

        val bounds = code.boundingBox ?: return false
        // ML Kit mengembalikan boundingBox dalam orientasi gambar setelah rotasi.
        // Untuk kamera portrait (90/270), tinggi gambar hasil rotasi = lebar proxy.
        val rotatedImageHeight = if (rotationDegrees == 90 || rotationDegrees == 270) {
            imageWidth
        } else {
            imageHeight
        }
        if (rotatedImageHeight <= 0) return false

        val barcodeCenterY = bounds.centerY().toFloat()
        val normalizedCenterY = barcodeCenterY / rotatedImageHeight.toFloat()

        // Zona toleransi di sekitar garis merah tengah preview.
        return normalizedCenterY in 0.44f..0.56f
    }

    private fun playBeep() {
        try {
            toneGenerator.startTone(ToneGenerator.TONE_PROP_BEEP, 140)
        } catch (_: Exception) {}
    }

    private fun onBarcode(code: Barcode) {
        val value = code.rawValue ?: return
        val now = System.currentTimeMillis()
        if (value == lastValue && now - lastSentAt < 1500) return
        lastValue = value; lastSentAt = now
        playBeep()
        val format = formatName(code.format)
        runOnUiThread { lastScan.text = "$value\nFormat: $format" }
        sendScan(value, format)
    }

    private fun connectToPc() {
        val host = ipInput.text.toString().trim()
        val port = portInput.text.toString().toIntOrNull() ?: 5055
        if (host.isBlank() || port !in 1..65535) { statusText.text = "Masukkan IP PC dan port yang benar"; return }
        targetHost = host
        targetPort = port
        if (!connecting.compareAndSet(false, true)) return
        statusText.text = "Menghubungkan..."
        networkExecutor.execute {
            try {
                socket?.close()
                socket = Socket(host, port).apply { tcpNoDelay = true; soTimeout = 0 }
                runOnUiThread { statusText.text = "Terhubung ke $host:$port"; connectButton.text = "SAMBUNG ULANG" }
            } catch (e: Exception) {
                runOnUiThread { statusText.text = "Gagal terhubung: ${e.message}" }
            } finally { connecting.set(false) }
        }
    }

    private fun sendScan(value: String, format: String) {
        networkExecutor.execute {
            try {
                var active = socket
                if (active == null || active.isClosed || !active.isConnected) {
                    val host = targetHost
                    val port = targetPort
                    if (host.isBlank()) throw IllegalStateException("Isi IP PC lalu tekan Hubungkan")
                    active = Socket(host, port).apply { tcpNoDelay = true }
                    socket = active
                }
                val encodedValue = Base64.encodeToString(value.toByteArray(StandardCharsets.UTF_8), Base64.NO_WRAP)
                val device = Base64.encodeToString(android.os.Build.MODEL.toByteArray(StandardCharsets.UTF_8), Base64.NO_WRAP)
                val line = "SCAN\t$encodedValue\t$format\t$device\t${System.currentTimeMillis()}\n"
                active.getOutputStream().write(line.toByteArray(StandardCharsets.UTF_8)); active.getOutputStream().flush()
                runOnUiThread { statusText.text = "Terkirim ke PC • $format" }
            } catch (e: Exception) {
                try { socket?.close() } catch (_: Exception) {}
                socket = null
                runOnUiThread { statusText.text = "Belum terkirim: ${e.message}" }
            }
        }
    }

    private fun formatName(format: Int): String = when (format) {
        Barcode.FORMAT_EAN_13 -> "EAN-13"; Barcode.FORMAT_EAN_8 -> "EAN-8"; Barcode.FORMAT_UPC_A -> "UPC-A"
        Barcode.FORMAT_UPC_E -> "UPC-E"; Barcode.FORMAT_CODE_128 -> "CODE-128"; Barcode.FORMAT_CODE_39 -> "CODE-39"
        Barcode.FORMAT_CODE_93 -> "CODE-93"; Barcode.FORMAT_CODABAR -> "CODABAR"; Barcode.FORMAT_ITF -> "ITF"
        Barcode.FORMAT_QR_CODE -> "QR"; Barcode.FORMAT_DATA_MATRIX -> "DATA-MATRIX"; Barcode.FORMAT_PDF417 -> "PDF417"
        Barcode.FORMAT_AZTEC -> "AZTEC"; else -> "UNKNOWN"
    }

    override fun onDestroy() {
        super.onDestroy()
        try { toneGenerator.release() } catch (_: Exception) {}
        try { socket?.close() } catch (_: Exception) {}
        scanner.close(); cameraExecutor.shutdown(); networkExecutor.shutdown()
    }
}
