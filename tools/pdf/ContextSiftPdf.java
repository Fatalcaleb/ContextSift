import java.io.File;
import java.io.IOException;
import java.io.StringWriter;
import org.apache.pdfbox.io.MemoryUsageSetting;
import org.apache.pdfbox.pdmodel.PDDocument;
import org.apache.pdfbox.pdmodel.PDPage;
import org.apache.pdfbox.pdmodel.encryption.InvalidPasswordException;
import org.apache.pdfbox.text.PDFTextStripper;

public final class ContextSiftPdf extends PDFTextStripper {
    private final String[] pages;
    private final StringWriter writer = new StringWriter();
    private int pageStart;

    private ContextSiftPdf(int count) throws IOException {
        pages = new String[count];
        setSortByPosition(true);
        setLineSeparator("\n");
        setParagraphEnd("\n");
        setPageEnd("");
    }

    @Override
    protected void startPage(PDPage page) {
        pageStart = writer.getBuffer().length();
    }

    @Override
    protected void endPage(PDPage page) throws IOException {
        if (writer.getBuffer().length() > 5_000_000) {
            throw new ExtractionLimit();
        }
        pages[getCurrentPageNo() - 1] = writer.getBuffer().substring(pageStart);
    }

    public static void main(String[] args) {
        try (PDDocument pdf = PDDocument.load(new File(args[0]), MemoryUsageSetting.setupMainMemoryOnly())) {
            int count = pdf.getNumberOfPages();
            if (count > 1500) {
                System.exit(3);
            }
            ContextSiftPdf stripper = new ContextSiftPdf(count);
            stripper.writeText(pdf, stripper.writer);
            StringBuilder output = new StringBuilder();
            output.append("{\"Title\":");
            appendString(output, pdf.getDocumentInformation().getTitle());
            output.append(",\"Pages\":[");
            for (int index = 0; index < count; index++) {
                if (index != 0) {
                    output.append(',');
                }
                appendString(output, stripper.pages[index] == null ? "" : stripper.pages[index]);
            }
            output.append("]}");
            System.out.print(output);
        } catch (InvalidPasswordException error) {
            System.exit(2);
        } catch (ExtractionLimit error) {
            System.exit(3);
        } catch (Exception error) {
            error.printStackTrace(System.err);
            System.exit(1);
        }
    }

    private static void appendString(StringBuilder target, String text) {
        if (text == null) {
            target.append("null");
            return;
        }
        target.append('"');
        for (int index = 0; index < text.length(); index++) {
            char value = text.charAt(index);
            switch (value) {
                case '"' -> target.append("\\\"");
                case '\\' -> target.append("\\\\");
                case '\n' -> target.append("\\n");
                case '\r' -> target.append("\\r");
                case '\t' -> target.append("\\t");
                default -> {
                    if (value < ' ') {
                        target.append(String.format("\\u%04x", (int) value));
                    } else {
                        target.append(value);
                    }
                }
            }
        }
        target.append('"');
    }

    private static final class ExtractionLimit extends IOException { }
}
