import java.awt.image.BufferedImage;
import java.io.File;
import javax.imageio.ImageIO;
import com.google.zxing.BinaryBitmap;
import com.google.zxing.RGBLuminanceSource;
import com.google.zxing.common.HybridBinarizer;
import com.google.zxing.qrcode.QRCodeReader;

class VerifyMediaQr {
    public static void main(String[] args) throws Exception {
        BufferedImage image=ImageIO.read(new File(args[0]));
        if(image==null) throw new IllegalStateException("Missing synthetic QR");
        int w=image.getWidth(), h=image.getHeight();
        int[] pixels=image.getRGB(0,0,w,h,null,0,w);
        BinaryBitmap bitmap=new BinaryBitmap(new HybridBinarizer(new RGBLuminanceSource(w,h,pixels)));
        String actual=new QRCodeReader().decode(bitmap).getText();
        if(!actual.equals(args[1])) throw new IllegalStateException("Synthetic QR did not decode to exact shared URI");
        System.out.println("PASS PW010: actual generated QR independently decoded to the exact synthetic shared URI");
    }
}
