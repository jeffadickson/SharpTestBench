`timescale 1ns/1ps
// Wishbone B4 32-bit SRAM (16 words = 64 bytes) supporting classic and pipelined cycles, byte SEL lanes, and ERR.
module wb_sram(
    input  wire        clk,
    input  wire        rst,
    input  wire        cyc,
    input  wire        stb,
    input  wire        we,
    input  wire [7:0]  adr,
    input  wire [31:0] dat_o,
    output reg  [31:0] dat_i,
    input  wire [3:0]  sel,
    output reg         ack,
    output wire        stall,
    output reg         err,
    input  wire [2:0]  cti,
    input  wire [1:0]  bte
);
    reg [31:0] mem [0:15];
    integer i;
    wire legal = (adr < 8'd64) && (adr[1:0] == 2'b00);

    assign stall = 1'b0;

    always @(posedge clk) begin
        if (rst) begin
            dat_i <= 32'b0;
            ack <= 1'b0;
            err <= 1'b0;
            for (i = 0; i < 16; i = i + 1) mem[i] <= 32'b0;
        end else begin
            ack <= 1'b0;
            err <= 1'b0;
            if (cyc && stb && !stall) begin
                if (legal) begin
                    ack <= 1'b1;
                    if (we) begin
                        for (i = 0; i < 4; i = i + 1)
                            if (sel[i]) mem[adr[5:2]][8*i +: 8] <= dat_o[8*i +: 8];
                    end else begin
                        dat_i <= mem[adr[5:2]];
                    end
                end else begin
                    err <= 1'b1;
                    dat_i <= 32'b0;
                end
            end
        end
    end
endmodule
