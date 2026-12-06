`timescale 1ns/1ps
// Synchronous Mode 0 (CPOL=0, CPHA=0) MSB-first SPI slave.
// Byte 0 returns 8'hA5; each subsequent byte N returns (received byte N-1) ^ 8'h5A.
module spi_echo(
    input  wire clk,
    input  wire rst_n,
    input  wire sclk,
    input  wire cs_n,
    input  wire mosi,
    output wire miso
);
    reg       prev_sclk;
    reg       prev_cs_n;
    reg [7:0] rx_shift;
    reg [7:0] tx_shift;
    reg [7:0] next_reply;
    reg [2:0] bit_cnt;
    reg       byte_done;

    assign miso = cs_n ? 1'b0 : tx_shift[7];

    always @(posedge clk) begin
        if (!rst_n) begin
            prev_sclk <= 1'b0;
            prev_cs_n <= 1'b1;
            rx_shift  <= 8'b0;
            tx_shift  <= 8'hA5;
            next_reply <= 8'hA5;
            bit_cnt   <= 3'b0;
            byte_done <= 1'b0;
        end else begin
            prev_sclk <= sclk;
            prev_cs_n <= cs_n;
            if (cs_n) begin
                bit_cnt <= 3'b0;
                byte_done <= 1'b0;
                if (!prev_cs_n) tx_shift <= 8'hA5;
            end else begin
                if (prev_cs_n) begin
                    bit_cnt <= 3'b0;
                    tx_shift <= 8'hA5;
                    byte_done <= 1'b0;
                end else if (sclk && !prev_sclk) begin
                    // Posedge SCLK: capture MOSI
                    rx_shift <= {rx_shift[6:0], mosi};
                    if (bit_cnt == 3'd7) begin
                        bit_cnt <= 3'b0;
                        next_reply <= {rx_shift[6:0], mosi} ^ 8'h5A;
                        byte_done <= 1'b1;
                    end else begin
                        bit_cnt <= bit_cnt + 3'd1;
                    end
                end else if (!sclk && prev_sclk) begin
                    // Negedge SCLK: advance MISO shift register or load next byte reply
                    if (byte_done) begin
                        tx_shift <= next_reply;
                        byte_done <= 1'b0;
                    end else begin
                        tx_shift <= {tx_shift[6:0], 1'b0};
                    end
                end
            end
        end
    end
endmodule
