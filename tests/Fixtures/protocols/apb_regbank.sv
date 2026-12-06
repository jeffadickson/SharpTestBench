`timescale 1ns/1ps
// APB4 32-bit register bank (16 words = 64 bytes) with byte strobes, 1 wait-state ready handshake, and PSLVERR on invalid addresses.
module apb_regbank(
    input  wire        clk,
    input  wire        presetn,
    input  wire        psel,
    input  wire        penable,
    input  wire        pwrite,
    input  wire [7:0]  paddr,
    input  wire [31:0] pwdata,
    input  wire [3:0]  pstrb,
    input  wire [2:0]  pprot,
    output reg  [31:0] prdata,
    output reg         pready,
    output reg         pslverr
);
    reg [31:0] regs [0:15];
    integer i;
    wire legal = (paddr < 8'd64) && (paddr[1:0] == 2'b00);

    always @(posedge clk) begin
        if (!presetn) begin
            prdata <= 32'b0;
            pready <= 1'b0;
            pslverr <= 1'b0;
            for (i = 0; i < 16; i = i + 1) regs[i] <= 32'b0;
        end else begin
            // Clear ready/err once access completes
            if (psel && penable && pready) begin
                pready <= 1'b0;
                pslverr <= 1'b0;
            end else if (psel && !penable) begin
                // Setup phase -> assert PREADY for next cycle (ACCESS phase)
                pready <= 1'b1;
                if (legal) begin
                    pslverr <= 1'b0;
                    if (pwrite) begin
                        for (i = 0; i < 4; i = i + 1)
                            if (pstrb[i]) regs[paddr[5:2]][8*i +: 8] <= pwdata[8*i +: 8];
                    end else begin
                        prdata <= regs[paddr[5:2]];
                    end
                end else begin
                    pslverr <= 1'b1;
                    prdata <= 32'b0;
                end
            end else if (!psel) begin
                pready <= 1'b0;
                pslverr <= 1'b0;
            end
        end
    end
endmodule
