`timescale 1ns/1ps
// TileLink-UL/UH 32-bit slave SRAM (16 words = 64 bytes) supporting Get (4), PutFullData (0), PutPartialData (1), and d_denied.
module tl_ul_mem(
    input  wire        clk,
    input  wire        rst,
    input  wire        a_valid,
    output wire        a_ready,
    input  wire [2:0]  a_opcode,
    input  wire [2:0]  a_param,
    input  wire [2:0]  a_size,
    input  wire [3:0]  a_source,
    input  wire [7:0]  a_address,
    input  wire [3:0]  a_mask,
    input  wire [31:0] a_data,
    input  wire        a_corrupt,
    output reg         d_valid,
    input  wire        d_ready,
    output reg  [2:0]  d_opcode,
    output reg  [1:0]  d_param,
    output reg  [2:0]  d_size,
    output reg  [3:0]  d_source,
    output reg         d_denied,
    output reg         d_corrupt,
    output reg  [31:0] d_data
);
    reg [31:0] mem [0:15];
    integer i;
    wire legal = (a_address < 8'd64);

    assign a_ready = !rst && !d_valid;

    always @(posedge clk) begin
        if (rst) begin
            d_valid   <= 1'b0;
            d_opcode  <= 3'd0;
            d_param   <= 2'd0;
            d_size    <= 3'd0;
            d_source  <= 4'd0;
            d_denied  <= 1'b0;
            d_corrupt <= 1'b0;
            d_data    <= 32'd0;
            for (i = 0; i < 16; i = i + 1) mem[i] <= 32'b0;
        end else begin
            if (d_valid && d_ready) begin
                d_valid <= 1'b0;
            end
            if (a_valid && a_ready) begin
                d_valid   <= 1'b1;
                d_param   <= 2'd0;
                d_size    <= a_size;
                d_source  <= a_source;
                d_corrupt <= 1'b0;
                d_denied  <= !legal;
                if (a_opcode == 3'd4) begin
                    // Get -> AccessAckData (1)
                    d_opcode <= 3'd1;
                    d_data   <= legal ? mem[a_address[5:2]] : 32'd0;
                end else begin
                    // PutFullData (0) / PutPartialData (1) -> AccessAck (0)
                    d_opcode <= 3'd0;
                    d_data   <= 32'd0;
                    if (legal) begin
                        for (i = 0; i < 4; i = i + 1)
                            if (a_mask[i]) mem[a_address[5:2]][8*i +: 8] <= a_data[8*i +: 8];
                    end
                end
            end
        end
    end
endmodule
