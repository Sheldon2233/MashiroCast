package com.genymobile.scrcpy.video;

import android.media.MediaCodec;
import android.media.MediaCodecInfo;
import android.media.MediaFormat;
import static android.media.MediaCodecInfo.CodecProfileLevel.*;

/** Shared SDR surface configuration for MediaProjection and the ADB server. */
public final class ScreenEncoding {
    private ScreenEncoding() {}

    public static void configure(MediaCodec codec, MediaFormat base, boolean wireless) {
        MediaFormat tuned=enhanced(base,codec.getCodecInfo(),wireless);
        if (tuned!=base) {
            try {
                codec.configure(tuned,null,null,MediaCodec.CONFIGURE_FLAG_ENCODE);
                return;
            } catch (MediaCodec.CodecException rejected) {
                if (rejected.isTransient()) throw rejected;
                codec.reset();
            } catch (IllegalArgumentException unsupported) {
                codec.reset();
            }
        }
        codec.configure(base,null,null,MediaCodec.CONFIGURE_FLAG_ENCODE);
    }

    // Each call returns a fresh format: an optional profile rejected in one
    // orientation must not poison the next configure or the basic retry.
    public static MediaFormat enhanced(MediaFormat base, MediaCodecInfo codec, boolean wireless) {
        if (!codec.isHardwareAccelerated()) return base;
        String mime=base.getString(MediaFormat.KEY_MIME);
        int desired;
        if (MediaFormat.MIMETYPE_VIDEO_AVC.equals(mime)) desired=AVCProfileHigh;
        else if (MediaFormat.MIMETYPE_VIDEO_HEVC.equals(mime)) desired=HEVCProfileMain;
        else if (MediaFormat.MIMETYPE_VIDEO_AV1.equals(mime)) desired=AV1ProfileMain8;
        else return base;
        MediaFormat f=new MediaFormat(base);
        f.setInteger(MediaFormat.KEY_MAX_B_FRAMES,0);
        f.setInteger(MediaFormat.KEY_COLOR_STANDARD,MediaFormat.COLOR_STANDARD_BT709);
        f.setInteger(MediaFormat.KEY_COLOR_RANGE,MediaFormat.COLOR_RANGE_LIMITED);
        f.setInteger(MediaFormat.KEY_COLOR_TRANSFER,MediaFormat.COLOR_TRANSFER_SDR_VIDEO);
        try {
            MediaCodecInfo.CodecCapabilities c=codec.getCapabilitiesForType(mime);
            if (!base.containsKey(MediaFormat.KEY_PROFILE)) {
                for (MediaCodecInfo.CodecProfileLevel p:c.profileLevels) {
                    if (p.profile==desired) {
                        f.setInteger(MediaFormat.KEY_PROFILE,desired);
                        break;
                    }
                }
            }
            // Never use CBR_FD (the encoder may drop frames to meet the cap).
            int cbr=MediaCodecInfo.EncoderCapabilities.BITRATE_MODE_CBR;
            if (wireless && !base.containsKey(MediaFormat.KEY_BITRATE_MODE)
                    && c.getEncoderCapabilities().isBitrateModeSupported(cbr)) {
                f.setInteger(MediaFormat.KEY_BITRATE_MODE,cbr);
            }
        } catch (RuntimeException badDeclaration) {
            return base;
        }
        return f;
    }
}
